# AGENTS.md: Monah Server

Instructions for coding agents (Claude Code, Codex, opencode, pi, Cursor, …) working on this repository.
Read this file in full before changing code. Human-facing docs are in [README.md](README.md) and [docs/](docs/).

## What this is

Monah Server is a Windows desktop app (WinUI 3, .NET 10, unpackaged, self-contained). It runs
**llama.cpp's `llama-server` in router mode** on a loopback port. In front of it sits its own
**authenticated, OpenAI-compatible gateway** (ASP.NET Core Kestrel, inside the app process).

```
clients ──HTTPS──> reverse proxy ──> gateway 0.0.0.0:8504 (API keys, quotas, usage) ──> llama-server router 127.0.0.1:8505
                                                    ├── /v1/images, /v1/3d ──> ComfyUI Desktop (workflows, auto model download)
                                                    └── /v1/audio ──> sherpa-onnx in-process (STT/TTS)
```

The window is the control center for this stack: dashboard, models, Hugging Face, API users, usage, playground,
agents, integrations, logs and settings. A typical setup serves `https://llm.example.com/v1` through a reverse
proxy, with a model id such as `monah`.

## Repository layout

| Path | What |
|---|---|
| `src/MonahServer/` | The app (one csproj). |
| `src/MonahServer/App.xaml(.cs)` | Startup order, tray menu, global brushes, single instance. |
| `src/MonahServer/MainWindow.xaml.cs` | Shell: title bar, NavigationView, page host, zoom, toasts, notification center. |
| `src/MonahServer/Core/` | Config (`AppConfig`, `ConfigStore`, `Secret`), paths, DPAPI, logging, localization, themes, notifications, backup. |
| `src/MonahServer/Gateway/` | Kestrel gateway, API users (`users.json`), usage database (SQLite). |
| `src/MonahServer/Services/` | llama-server process, router client, model catalog and presets, GGUF reader, Hugging Face, agents, integrations, system monitor, autostart and firewall. |
| `src/MonahServer/Controls/` | UI kit (`Ui`), responsive panels (`AdaptiveGrid`, `VariableWrap`), `ZoomHost`, charts. |
| `src/MonahServer/Pages/` | One code-built `UserControl` per page (no XAML pages). |
| `src/MonahServer/Assets/i18n/` | `en.json` (fallback) and `he.json` UI strings. |
| `tools/` | Build, deploy, screenshot and click helpers, secret import, doc, string and wiki generators, `version.py`, git hooks (`tools/hooks`). |
| `.github/workflows/` | CI, automatic release, installer test on Windows, wiki sync, download stats. |
| `docs/` | Architecture, development, API, config, security, troubleshooting, changelog, pages, user guide, code reference. |
| `installer/` | Inno Setup script (`MonahServer.iss`), `setup-deps.ps1` (hardware detection and dependency downloads), `make-assets.py` (72Nation wizard images); output goes to `release/`. |

## Build, run and deploy

```powershell
powershell -File tools\build.ps1          # Release x64 build; prints errors only
powershell -File tools\deploy.ps1         # build + stop the running app + mirror to %USERPROFILE%\MonahServer\app + start
powershell -File tools\snap.ps1 -Out C:\path\shot.png   # screenshot of the app window (PrintWindow)
powershell -File tools\click.ps1 -Name "Models"          # invoke or select a UI element by automation name
powershell -File tools\click.ps1 -Name "Download" -Index 1  # the second match (only invokable or selectable elements)
powershell -File tools\type.ps1 -Name "Search models" -Text "qwen"  # type into a box found by name or placeholder
powershell -File tools\release.ps1        # version from the csproj -> build, docs, stage, installer, release\MonahServer-<ver>-Setup.exe + .sha256
python tools\gen-docs.py                  # regenerate docs/CODE-REFERENCE.md and docs/CONFIG.md
python tools\gen-option-strings.py        # regenerate opt.* strings in en.json from Services/ModelOptions.cs
powershell -File tools\setup-dev.ps1     # once per clone: git hooks (Conventional Commits, version check + build before push)
python tools/version.py plan             # what the next release would be (see Releases and versions)
powershell -File tools\downloads.ps1     # release download counts from GitHub
```

- Use `dotnet build`, not `dotnet publish`. Unpackaged WinUI needs the full build output (`.xbf`, `.pri`, `Assets`).
- `deploy.ps1` restarts the production server: clients see a short outage while the model reloads (about 30 s at 1M context).
- Startup failures are written to `%USERPROFILE%\MonahServer\logs\crash.log` and the daily log.
- There is no unit-test project. Verify behaviour by building, deploying, calling the API (see
  [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md#testing)) and taking screenshots at several window widths.

## Hard rules

1. **Secrets.** Never print, log, commit or paste API keys, the Hugging Face token or passwords. Not in commands, test
   output, docs or commit messages.
   - API keys are stored only as SHA-256 hashes (`users.json`); `ApiUser.KeyPreview` holds 8 + 4 characters for display.
   - Other secrets are `Secret` values (DPAPI, CurrentUser, entropy `MonahServer.v2`) in `monah.json`.
   - In PowerShell tests, read a key into a variable and send it in a header. Never echo it, and remember that error
     messages can echo arguments. `H` is an alias of Get-History, so don't name functions `H`.
2. **The app never reads key text files.** All configuration goes through `config\monah.json` (`ConfigStore`).
   One-time imports use `tools/import-secrets.ps1`.
3. **Every option is configurable.** A new behaviour needs a field in `AppConfig` (with a `///` summary), a control in
   `SettingsPage`, and strings in **both** `en.json` and `he.json`.
4. **Every visible string is localized.** Use `Loc.T("key")` or `Loc.F("key", args)`. Add the key to `en.json` and
   `he.json` with the same `{0}` placeholders. Hebrew renders right-to-left, so check layouts in RTL too.
5. **Layouts are responsive and relative.**
   - Build pages with `Ui.Page`, `Ui.Cards` (`AdaptiveGrid`), `Ui.SettingRow` and `VariableWrap`. No fixed widths for
     content; use `MinWidth` only on inputs.
   - The whole window is zoomed by `ZoomHost` (`Appearance.UiScale`, default 0.9); don't counter-scale inside pages.
6. **models.ini** must be UTF-8 **without** BOM. Its keys are llama-server flag names without dashes. `mmap` is not a key:
   use `load-mode`; draft limits are `spec-draft-n-max` / `spec-draft-n-min`. `PresetStore.Save` writes a `.bak` first.
7. **Don't change public behaviour** without updating docs:
   - `docs/API.md` (gateway);
   - `docs/PAGES.md` and `docs/USER-GUIDE.md` (UI);
   - `docs/CHANGELOG.md`;
   - never edit the `<!-- release:start -->` blocks in README.md and docs/USER-GUIDE.md: `tools/version.py` writes them
     (`python tools/version.py check` fails when they don't show the csproj version);
   - then run `python tools/gen-docs.py`.
8. **Git:** commit only when asked. Never commit `bin/`, `obj/` or anything from `%USERPROFILE%\MonahServer`.

## Conventions

- C# 13 / .NET 10, nullable enabled, file-scoped namespaces (`MonahServer.Core`, `.Gateway`, `.Services`, `.Controls`, `.Pages`).
- UI is built in code, not XAML. Pages are `UserControl`s that subscribe in `Loaded` and unsubscribe in `Unloaded`.
  Live widgets are created once and updated in place: never rebuild a chart every tick.
- Colors come from theme brushes (`Ui.B("AppAccent")` …), never literal colors in pages. `ThemeService` mutates the
  shared brushes, so a theme switch needs no page rebuild.
- Cross-thread UI updates go through `DispatcherQueue.TryEnqueue`.
- Notifications: `Notifier.Event(key, …)` for events the user can configure, `Notifier.Show(...)` for direct feedback.
- Logging: `AppLog.Info/Warn/Error(source, message)`. llama-server output goes through `AppLog.Server`.
- Every public type and member gets a `///` summary. `docs/CODE-REFERENCE.md` is generated from them.

## Common tasks

| Task | Where |
|---|---|
| Add a page | New `Pages/XPage.cs` built with `Ui.Page`; add `(tag, "nav.x")` to `MainWindow.PageList`, a glyph, a case in `MainWindow.Navigate`, strings, and docs. |
| Add a llama-server option to the model editor | `Services/ModelOptions.cs` catalog, then `python tools/gen-option-strings.py` and translate the new `opt.*` keys in `he.json`. |
| Add a setting | `Core/AppConfig.cs` (with `///`), a row in `Pages/SettingsPage.cs`, `set.<key>` and `set.<key>.desc` strings in both languages. |
| Add a theme | `Core/ThemeService.cs` `Themes` list, plus a `theme.<id>` string. |
| Add a language | `Assets/i18n/<code>.json` (copy `en.json`) and an entry in `Loc.Languages` (set `Rtl` for RTL scripts). |
| Add a gateway endpoint | `GatewayHost.Handlers[path] = handler` (see `Services/Integrations.cs`); document it in `docs/API.md`. |
| Add a notification event | `Notifier.EventKeys`, default mode in `NotificationsConfig.Events`, `notify.<key>` and `.desc` strings. |

## Environment facts

- Data folder: `%USERPROFILE%\MonahServer`, holding `config\`, `data\usage.db`, `logs\`, `backups\`, `agents\`, `llama.cpp\`
  and `models.ini`. Installed app: `%USERPROFILE%\MonahServer\app`.
- `reasoning_effort` values for Qwen-family thinking models are off/low/high/xhigh. The gateway maps medium→high,
  minimal→low and max→xhigh.
- Machine-specific facts (GPUs, model paths, public URL) go in `AGENTS.local.md`, which is git-ignored and imported by
  `CLAUDE.md` when present.

## Releases and versions

- Versions are `MAJOR.FEATURES.FIXES`. The source of truth is `<Version>` in `src/MonahServer/MonahServer.csproj`
  (with `AssemblyVersion`, `FileVersion`, `InformationalVersion` and the installer's `AppVersion` kept in step by
  `tools/version.py`). **Don't edit versions by hand**: write Conventional Commit messages and let the workflow bump.
  - `fix:` `perf:` `security:` `revert:` → FIXES; `feat:` → FEATURES; `!` after the type or a `BREAKING CHANGE:`
    footer → MAJOR; `docs:` `chore:` `ci:` `build:` `test:` `style:` `refactor:` → no release.
- **On every push to `main`** `.github/workflows/release.yml` plans the version, builds the installer on Windows, runs
  `test-release.yml` (silent install with dependency downloads, gateway check and uninstall on Windows Server 2022 and
  2025), and only then commits `chore(release): vX.Y.Z`, tags it and publishes the GitHub release with
  `MonahServer-X.Y.Z-Setup.exe` and its `.sha256`. Installed apps update from it (`updates.appRepo`, default
  `72nation/monah-server`); the updater refuses a setup whose hash does not match.
- After a release the workflow has pushed a commit to `main`: `git pull` before your next commit.
- Other workflows: `ci.yml` (branches and pull requests), `wiki.yml` (docs → GitHub wiki through
  `tools/wiki-sync.py`; edit `docs/`, never the wiki), `download-stats.yml` (daily download counts on the `stats`
  branch), and `maintenance.yml` (Claude Code on a Claude subscription via the `CLAUDE_CODE_OAUTH_TOKEN` secret, or OpenAI Codex
  via `OPENAI_API_KEY`; Claude wins when both are set: pull request reviews, first
  replies to new issues, fix pull requests for failed CI or Release runs on `main`, and a weekly health check. It
  only opens pull requests on `maintenance/*` branches and never pushes to `main`). Without either secret, a failed run
  on `main` opens a `ci-failure` issue with the logs instead: reply `@codex fix this` and the ChatGPT Codex connector
  (ChatGPT plan, no API key) opens a fix pull request. Codex also reviews pull requests when Code Review is on for this
  repository in ChatGPT.
- Merge maintenance pull requests with **Rebase and merge** so the commits keep their author (Andre Ross).
- Never add AI co-author or session trailers to commits, pull requests or release notes.
- Local hooks (`tools/setup-dev.ps1`): `commit-msg` checks the message format; `pre-push` runs
  `tools/version.py check` and a Release build (`MONAH_SKIP_BUILD=1` skips the build).
- Credits and links come from `Core/Branding.cs` (Andre Ross · 72Nation LLC). The app icon (`Assets\monah.ico`) is not
  the company logo. Installer branding is committed in `installer/assets`; `make-assets.py` regenerates it from the
  brand folder when that folder exists.

## Gotchas

- sherpa-onnx 2.x ships no espeak: English Kitten/Piper/Kokoro voices need `lexicon-en-us.txt`
  (`SpeechService.EnsureLexiconAsync`). espeak-only voices (most non-English Piper) don't work; Meta MMS voices do.
- Internet `HttpClient`s come from `Core.Net` (direct connection unless `network.useSystemProxy`): the system-proxy
  path measured ~30 KB/s versus ~12 MB/s direct on this PC.
- `UpdateService` swaps llama.cpp folders: don't hold files open under the llama.cpp folder during an update.
