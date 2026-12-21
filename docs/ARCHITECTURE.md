# Architecture

## Overview

Monah Server is one Windows process, `MonahServer.exe`, plus one child process, `llama-server.exe`.

```
┌──────────────────────────── MonahServer.exe ────────────────────────────┐
│  WinUI 3 window (MainWindow + Pages)      Tray icon (Win32 NotifyIcon)  │
│        │ events / DispatcherQueue                                       │
│  ┌─────┴──────────────── services (singletons on App) ───────────────┐  │
│  │ ServerManager ─ starts/stops llama-server, restarts on crash      │  │
│  │ RouterClient  ─ /models, /models/load, /props, /slots (internal)  │  │
│  │ PresetStore   ─ models.ini                                        │  │
│  │ SystemMonitor ─ CPU/RAM/net/disks + nvidia-smi stream             │  │
│  │ HuggingFace, ModelFactory, AgentConfigurator, Integrations        │  │
│  └───────────────────────────────────────────────────────────────────┘  │
│  GatewayHost (Kestrel 0.0.0.0:8504)                                     │
│    auth (UsersStore) → limits → rewrite → proxy → usage sniff (UsageDb) │
└──────────────┬───────────────────────────────────────────────────────────┘
               │ HTTP, Authorization: Bearer <internal key>
        llama-server --models-preset models.ini  (router, 127.0.0.1:8505)
               │ spawns one llama-server child per loaded model
```

The app and llama-server are tied by a Windows **job object** (`Services/JobObject.cs`), so llama-server and its
children die with the app, even after a crash.

## Startup (App.LaunchAsync)

1. Take the single-instance mutex; a second launch tells the first instance to show its window and exits.
2. Load the config: `ConfigStore.Load`, which creates `monah.json` with defaults or moves a broken file aside.
3. `Backup.MigrateV1`: import `settings.json` from v1 once.
4. `Loc.Load` (language), then `AppLog` and pruning of old log files.
5. `UsersStore.Load`, then `UsageDb.Init` and `Prune`.
6. Create `PresetStore`, `ServerManager`, `RouterClient` and `SystemMonitor`.
7. `GatewayHost.InternalKey`: the gateway authenticates to the router with a random key from `config\internal.key`.
8. `Integrations.Register`: add the gateway handlers for images and audio.
9. `Notifier.Register`: Windows notifications.
10. Create `MainWindow` (theme, zoom, shell) and `TrayIcon`.
11. Start the 3-second poll of the router's model list (`RefreshModelsAsync`), which raises model loaded and unloaded
    notifications.
12. Start the gateway: `GatewayHost.StartAsync`.
13. Start the router if `general.startServerOnLaunch` is on.
14. Show the window, unless launched with `--tray` and `startMinimizedToTray` is on.

Any exception in steps 1–14 is written to `logs\crash.log` and the daily log.

## Request path (gateway)

`Gateway/GatewayHost.cs`, method `Handle`, in order:

1. **CORS** headers; `OPTIONS` returns 204.
2. `/health` and `/v1/health` answer without a key: 200 when the router runs, 503 when it doesn't.
3. Paths that are not API paths return 404, unless `network.exposeWebUi` is on.
4. **Authentication.** The key comes from `Authorization: Bearer`, `x-api-key` or `api-key` and is looked up by
   SHA-256 hash in `UsersStore`, with a constant-time compare. The request fails with:
   - 401 if the key is missing or unknown;
   - 403 if the user is disabled or expired.
5. **Admin-only paths** (`/models/load`, `/models/unload`, `/models/sse`, `/slots`, `/metrics`, POST `/props`) return
   403 for non-admins.
6. **Limits:** requests per minute, monthly token quota (from `UsageDb.TokensThisMonth`) and concurrent requests.
   Any of these returns 429.
7. **Custom handlers** (`GatewayHost.Handlers`): images and audio go to `Services/Integrations.cs`.
8. **Body rewrite** for JSON POSTs:
   - check the allowed models (403);
   - apply `reasoning_effort` aliases;
   - add `stream_options.include_usage` to streaming requests so the usage is reported.
9. **Proxy** to `127.0.0.1:<internalPort>` with the internal key. Responses stream back unbuffered, including SSE.
10. **Usage sniffing:** `UsageSniffer` reads token counts from the JSON body or the final SSE chunk. A row
    (user, model, endpoint, status, tokens, duration, IP) is queued to `UsageDb`, and `GatewayHost.Request` fires for
    live widgets.

## Threads

- **UI thread:** WinUI dispatcher. Everything that touches UI goes through `DispatcherQueue.TryEnqueue`.
- **Kestrel thread pool:** gateway requests.
- **SystemMonitor:**
  - a `System.Threading.Timer` samples CPU, RAM, network and disks;
  - a long-running `nvidia-smi -lms` process streams GPU lines;
  - it raises `Sampled` once per interval.
- **GpuPlacement** probes the configured llama-server with `--list-devices` outside the UI thread. It only combines GPUs within one backend and preserves device-specific margins when sorting. ServerManager serializes writes to `config/router.runtime.ini` and replaces the file atomically. The router uses this copy while automatic placement is enabled. Cold loads update only the requested model. Explicit reloads rebuild from the saved INI. A failed probe leaves selection to the backend.
- **ComfyGpu** uses a process-local CUDA UUID only for eligible NVIDIA Desktop launches. It does not change system environment variables or Desktop settings.
- **ServerManager** reads llama-server's stdout and stderr asynchronously into `AppLog.Server`.
- **UsageDb** writes on a background queue (SQLite WAL), so the gateway never waits for disk.
- **HuggingFace** downloads run as tasks with progress events.

## UI composition

- `MainWindow` builds the shell in code:
  - custom title bar, holding the status pill and the language, theme and notification buttons;
  - `NavigationView` (Auto mode: left pane, then compact, then minimal as the window narrows);
  - a `ContentControl` page host;
  - the toast stack.
- The whole shell sits inside `Controls/ZoomHost`. It lays content out at (size ÷ zoom) and draws it with a
  `ScaleTransform`, so **Interface size** scales everything while the responsive panels still see their real space.
- Pages are code-built `UserControl`s (`Pages/*.cs`). Each uses:
  - `Ui.Page(title, subtitle)`: a scroll viewer, a header whose actions wrap below 720 px, padding that adapts to
    the width, and the `MaxContentWidth` limit;
  - `Ui.Cards(min, maxCols)` (`AdaptiveGrid`): the number of columns comes from the width, children stretch to the
    column width, spans are clamped, and rows share their height;
  - `Ui.SettingRow`: the control moves under its title below 460 px;
  - `VariableWrap`: button rows that wrap.
- **Themes:** `ThemeService.Apply` mutates the `Color` of shared `SolidColorBrush` resources (`AppBackground`,
  `AppAccent`, `Chart1..6`, …) and tints WinUI's own brushes, so everything recolors without rebuilding pages.
  Read-only system brushes are skipped.
- **Localization:** `Loc.T` and `Loc.F` read `Assets/i18n/<code>.json`, falling back to English. A language change
  sets `FlowDirection` (RTL for Hebrew) and rebuilds the navigation and the current page.

## Data files

| File | Content | Written by |
|---|---|---|
| `%USERPROFILE%\MonahServer\config\monah.json` | All settings; secrets DPAPI-encrypted | `ConfigStore` |
| `config\users.json` | API users (hash, preview, role, limits) | `UsersStore` (atomic temp + move) |
| `config\internal.key` | Gateway ↔ router key (random, regenerated if missing) | `ServerManager` |
| `models.ini` | llama-server model presets (UTF-8 without BOM) | `PresetStore` (+ `.bak`) |
| `data\usage.db` | SQLite, one row per request | `UsageDb` |
| `logs\monah-YYYYMMDD.log`, `logs\server-YYYYMMDD.log`, `logs\crash.log` | App and gateway log, llama-server log, startup failures | `AppLog` |
| `backups\*.monahbackup` | Zip: chosen parts of the above | `Backup` |
| `agents\` | Launchers (e.g. `claude-monah.cmd`) and backups of agent configs | `AgentConfigurator` |

## Design decisions

- **A gateway in the app, not llama-server's `--api-key`.** Per-user keys, roles, limits, quotas, usage accounting and
  reasoning-effort aliases are not possible with llama-server alone. The router stays on loopback with a random key.
- **Router mode.** One llama-server manages all models, with on-demand loading, idle unloading and per-model presets.
  The app only edits `models.ini` and calls `/models/load` and `/models/unload`.
- **Hashed keys.** A leak of `users.json` does not reveal keys. Generated keys carry 240 bits of entropy.
- **DPAPI for secrets.** The Hugging Face token and integration keys are readable only by this Windows account.
  Backups keep them encrypted.
- **UI built in code.** Every page is built from a small UI kit, which keeps sizes, spacing and responsive behaviour
  consistent and avoids XAML compiler issues with unpackaged WinUI.
- **`dotnet build` output, not `publish`.** Publishing unpackaged WinUI drops `.xbf` and `.pri` files.
