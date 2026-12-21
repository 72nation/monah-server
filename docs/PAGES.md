# Monah Server page reference

One section per page: what it shows, what every button does, where its data comes from and how it updates. For task-oriented instructions see [USER-GUIDE.md](USER-GUIDE.md). UI labels are the English strings from `src/MonahServer/Assets/i18n/en.json`.

Source paths are relative to `src/MonahServer/`.

## Shared layout rules

These apply to every page and are referred to below.

- **Page header** (`Ui.Page`). Title, subtitle and an action area (a `VariableWrap`, so buttons wrap among themselves). When the header is narrower than **720 px**, the actions move to a second row under the title and align to the start side. The page body is a vertical scroller; side padding is 14 px under 600 px, 24 px under 1000 px, 36 px otherwise. The body's maximum width is **Content width** (Settings > Personalization; 0 = full window).
- **AdaptiveGrid** (`Ui.Cards(minItemWidth, maxColumns, spacing)`). Columns = floor((width + spacing) ÷ (min width + spacing)), clamped to 1…max. Every card stretches to its column. `Span` makes a card cover several columns (clamped to the current count); `FullRow` makes it cover the whole row. With `EqualRowHeights` (default on) cards in a row share its height. With `FillRows`, the last card of an incomplete row widens to fill it. Below, "AdaptiveGrid 340/3" means min width 340 px, at most 3 columns.
- **SettingRow** (`Ui.SettingRow`). Title and description on the start side, the control on the end side. Under **460 px** row width, the control moves below the text and aligns to the start side.
- **Zoom.** The whole window sits in a `ZoomHost` (`Appearance.UiScale`, 0.6–1.5). The layout sees the window size divided by the zoom, so all widths above are in unzoomed pixels.
- **RTL.** In Hebrew the root `FlowDirection` is right-to-left and every layout mirrors.

## Shell: title bar, navigation, toasts

**Source:** `MainWindow.xaml.cs`, `App.xaml.cs` (tray).

### Title bar

| Element | Shows / does |
|---|---|
| Icon and "Monah Server" | Fixed. |
| Status pill | Dot colour by `ServerManager.State`: green Running, amber Starting/Stopping, red Crashed, grey Stopped. Text = `App.StatusText` (**Running**, **Starting…**, **Stopping…**, **Error**, **Stopped**), plus `· gateway not listening` when `GatewayHost.Running` is false. Updated on `ServerManager.StateChanged`, `GatewayHost.StateChanged` and `ThemeService.Changed`. |
| **Downloads** button | Download glyph (green while a download runs, teal when idle), a 64 px progress bar and the overall percentage of all running Hugging Face downloads (model downloads only; updates have their own button). Tooltip **{n} downloading · {percent}** or **No downloads running.** Click: flyout with one row per download (title, bar, `LineOf` status line) and **Open Hugging Face**. A 500 ms `DispatcherTimer` updates the bar and text in place; flyout rows are rebuilt only when the set of downloads or their states change (`_dlSig`). Source: `MainWindow.Downloads.cs`. |
| **Updates** button | Hidden while everything is up to date. Shown when an update of Monah Server, llama.cpp or ffmpeg (managed copy) is available: violet sync glyph with a pink dot, tooltip **{n} update(s) available** and the versions. While one installs: blue glyph, a 64 px progress bar and the percentage (tooltip **Installing {0} · {1}**). Click: flyout with one row per update (name and new version, **Installed … · newest …** or the live progress line, **Update** and **Skip this version**), **Check now** and **Open Updates**. Updated on `UpdateService.Changed` and by the 500 ms title-bar timer, in place. Source: `MainWindow.Updates.cs`. |
| **Language** button | Menu of `Loc.Languages` (English, עברית) as radio items. Click: saves `Appearance.Language`, calls `Loc.Load`. |
| **Theme** button | Menu of `ThemeService.Themes` as radio items. Click: saves `Appearance.Theme`, calls `ApplyAppearance()`. |
| **Notifications** (bell) | Opens the notification center flyout. An `InfoBadge` shows `Notifier.Unread`; hidden at 0. Updated on `Notifier.HistoryChanged`. |

| **Minimize**, **Maximize/Restore**, **Close** | Drawn by the app inside `ZoomHost` (`AppWindow.TitleBar` is hidden with `SetBorderAndTitleBar(true, false)`), so they scale with the interface size like the rest of the window. The maximize glyph follows `AppWindow.Changed`. **Close** behaves like Alt+F4 (close to tray or confirm exit). Close turns red on hover. |

Title-bar icons are coloured: updates violet (blue while installing), downloads green/teal, language cyan, theme pink, bell amber.

**Update overlay** (`BuildUpdateOverlay`, `MainWindow.Downloads.cs`): while `UpdateService.Stage` is not empty, the whole window is covered by an acrylic blur (tint `AppBackground`, 0.55) with a centred 440 px card: the 72Nation crest, **Updating Monah Server**, **Version {0}**, percentage, progress bar, bytes and speed, a progress ring and the stage text (**Downloading the update…**, **Checking the download…**, **Installing. Monah Server restarts by itself in a moment.**, **Restarting…**). On failure it shows **The update failed: {0}** and a **Close** button (`UpdateService.Dismiss`). Updated in place on `UpdateService.Changed`.

Drag regions: `UpdateDragRegions()` marks the title-bar actions and caption buttons as `Passthrough` with `InputNonClientPointerSource`, recomputed on size, zoom and layout changes; the rest of the bar drags the window and double-click maximizes.

### Navigation

`NavigationView` with `PaneDisplayMode = Auto`: expanded pane at 1100 px and wider (pane 230 px), compact (icons) from 640 px, minimal (hamburger) below. In minimal mode the page host gets a 40 px top margin so the floating menu button does not cover content. Items come from `MainWindow.PageList`; **Settings** and **Help & About** are in the footer. **Workflows** expands into one sub-item per type (All, Image, Image edit, 3D, Video, Audio), tagged `workflows:<task>`. `Navigate(tag)` creates a new page instance each time; `Show(page)` hosts pages that are not in the menu (model editor, a user's usage page, playground for a given model). Each page enters with an `EntranceThemeTransition`.

Window: initial size min(1360, 85 % of work area) × min(880, 88 %), centered; minimum 440 × 520.

Closing: with `General.CloseToTray` the window hides (`App.OnWindowHidden` shows the tray balloon **Monah Server is still running** once per session). Otherwise `ConfirmExitAsync` asks **Exit Monah Server?** (if `General.ConfirmExit`) and calls `App.ExitAppAsync`.

On `Loc.Changed` the shell rebuilds the menu items, reapplies flow direction and re-navigates to the current page.

### Zoom shortcuts

Keyboard accelerators on the root: **Ctrl + =/+** and **Ctrl + numpad +** add 0.05, **Ctrl + -** and **Ctrl + numpad -** subtract 0.05 (clamped 0.6–1.5), **Ctrl + 0** sets 0.9. Each saves `Appearance.UiScale`, calls `ApplyZoom()` and shows the toast **Interface size N%**.

### Toasts

`Notifier.Toast` → `ShowToast`. Only shown while the window is visible. Stack in the bottom end corner, max width 380, at most 4 (oldest removed). Each has a coloured bar and icon by kind (success, warning, error, info), title, optional message and a **Close** button. Lifetime = max(2, `Notifications.ToastSeconds`) seconds, +4 s for errors. Under Mica themes the card uses the acrylic brush; otherwise a solid backing.

### Notification center

Flyout (360 px wide, list max height 460) built from `Notifier.Snapshot()` each time it opens; shows up to 80 entries with icon, title (bold when unread), message and relative time, or **No notifications.** Header buttons: **Mark all as read** (`Notifier.MarkAllRead`), **Clear all** (`Notifier.ClearHistory`, closes the flyout), **Settings** (navigates to Settings). Closing the flyout marks all as read.

Only `Notifier.Event` entries are recorded (history max 300; identical key + message throttled to one per 60 s). Each event's mode (`Notifications.Events`: both/app/windows/off) decides whether it also produces a toast and/or a Windows notification; "off" still records it. `Notifier.Show` is direct UI feedback and is not recorded.

### Tray

`TrayIcon` (`App.BuildTrayMenu`). Left-click or keyboard select opens the window; right-click opens the menu. Tooltip: `Monah Server · <state>` and `:<port> · <loaded models or "no model loaded">`, updated on server, gateway, language and model changes. The menu is rebuilt each time it opens (it reloads `models.ini`):

**Open Monah Server** · **Server**: state (disabled) · **Gateway**: `:port` or **Stopped** (disabled) · **Start server** / **Restart server** / **Stop server** (enabled by state) · **Models** › per model `<id> — <status>` with **Load** / **Unload** (disabled while the server is off) · **Go to** › every page · **Copy public endpoint** · **Copy local endpoint** · **Open data folder** · **Start with Windows** (checked state from `Autostart.IsEnabled`; toggles it) · **Exit (stops the server)** (calls `ExitAppAsync` with no confirmation).

A second app instance calls `TrayIcon.SignalExisting()`, which brings the running window to the front, and exits.

### Background refresh

`App` polls `RefreshModelsAsync()` every 3 s (and on server state changes): it calls `RouterClient.GetModelsAsync()` when the server is running, raises `model.loaded` / `model.unloaded` events on status changes, updates the tray and raises `App.ModelsChanged`. Every 2 minutes it flushes users' last-used data (`UsersStore.FlushTouches`).

---

## Dashboard

**Source:** `Pages/DashboardPage.cs`

**Purpose:** live overview of the model server, hardware and traffic. Every widget is built once and updated in place.

**Header actions:** **Open playground** (navigates to Playground), **Logs** (navigates to Logs).

Each of the six sections can be hidden in Settings > Personalization > **Dashboard sections** (`Appearance.DashboardHidden`, ids `hero`, `endpoints`, `stats`, `gauges`, `charts`, `details`). Hidden sections are not built; the setting is read when the page is created.

### Widgets

| Section | Widget | Shows |
|---|---|---|
| Status (`hero`) | **Model server** card (spans 2 columns) | State text coloured by state. Subtitle **Up for {uptime} · port {port} · {loaded models with context}**, plus `· gateway not listening: <error>` when the gateway is down. Buttons: **Start server** when stopped or crashed; **Restart server** and **Stop server** when running or starting. Four fact tiles: **Model** (first loaded model, `+N` if more), **Context**, **VRAM in use** (sum used / sum total over all GPUs), **Gateway** (`:port · N active` or **gateway not listening**). |
| Endpoints (`endpoints`) | **Endpoints** card | **Public (internet)** = `Network.PublicUrl`; **This PC** = `http://127.0.0.1:<port>/v1`; **Local network** = `http://<first 192.168.x.x IPv4 of an up interface, else localhost>:<port>/v1`. Each has a **Copy** button (copies and toasts **Copied to the clipboard**). **Test public endpoint** runs `RouterClient.TestPublicAsync(PublicUrl, null)`: a GET to `<PublicUrl>/models` without a key, 10 s timeout, and shows "Reachable: without a key the server answered HTTP {code} in {ms} ms (401 means it is protected, as it should be)." or **Not reachable:** with the error. |
| Stat tiles (`stats`) | **Requests** | Sum of requests in the monitor history; sub **in the last {HistoryMinutes} minutes**. |
| | **Tokens per second** | Average of the last 10 token samples; sub **{n} tokens in the window**. |
| | **Active now** | `GatewayHost.InFlight`; sub **requests in progress**. |
| | **Loaded models** | `loaded/total presets`; sub = loaded ids or **no model loaded**. |
| | **API Users** | Enabled users; sub **enabled of {total}**. |
| Gauges (`gauges`) | **Live hardware** card | Ring gauges: CPU %, RAM used GB (**of N GB RAM**), and for each GPU a load gauge (`GPUn · temp °C`) and a VRAM gauge (**GPUn · of N GB**). GPU gauges are rebuilt when the GPU count changes. |
| Charts (`charts`) | **CPU and memory** | CPU and RAM %, fixed 0–100. |
| | **GPU load** | One series per GPU, 0–100. Legend rebuilt with the GPUs. |
| | **Video memory** | VRAM % per GPU, 0–100. |
| | **Token throughput** | Tokens per sample. |
| | **Requests** | Requests and **Errors** per sample. |
| | **Network** | **Download** and **Upload** rates. |
| Details (`details`) | **Graphics cards** | Per GPU: `GPUn · name`, a line **{temp} °C · {power} of {limit} W · fan {fan}% · {clock} MHz · {used} of {total} GB**, **Video memory** meter and **GPU load** meter. Without GPUs: **No NVIDIA GPU found (nvidia-smi is not available).** |
| | **Models** | Each preset with `ctx · KV type · N concurrent`, a status chip, and a **Load** / **Unload** icon button (disabled unless the server is running). Without presets: **No models configured**. Re-rendered only when names or statuses change. |
| | **Latest requests** | The last 8 gateway requests: status chip (green < 400, red otherwise), `user · model`, `endpoint · tokens`, duration and time. Empty: **No requests yet. They appear here as they arrive.** |
| | **Disks** | Each fixed drive with **{free} GB free of {total} GB** and a used-space meter. |

Chart height = `Appearance.ChartHeight` clamped 80–400, read when the page is created. Chart capacity = `SystemMonitor.HistoryLength`.

### Actions

| Action | Calls |
|---|---|
| **Start server** | `ServerManager.Start()` |
| **Restart server** | `ServerManager.RestartAsync()` |
| **Stop server** | `ServerManager.StopAsync()` |
| Model **Load** / **Unload** | `App.LoadModelAsync` / `App.UnloadModelAsync` (router `/models/load`, `/models/unload`) |
| Copy | `App.CopyText` |
| **Test public endpoint** | `RouterClient.TestPublicAsync` |

No confirmations on this page.

### Data and updates

`SystemMonitor` (CPU, RAM, network, disks, GPUs via a persistent `nvidia-smi -lms` loop, gateway traffic counters), `ServerManager`, `App.LastModels`, `PresetStore.Models`, `GatewayHost`, `UsersStore.All`.

Subscriptions while loaded: `SystemMonitor.Sampled` → `Tick()` (every `Monitoring.SampleIntervalMs`, default 1 s) updates hero text, facts, tiles, gauges and charts; disks re-render when the clock second is a multiple of 5. `ServerManager.StateChanged` → hero state and buttons. `App.ModelsChanged` → models card. `GatewayHost.Request` → latest requests.

### Responsive

Top row AdaptiveGrid 340/3 with `FillRows` (status card spans 2; when it takes a full row the endpoints card widens). Fact tiles AdaptiveGrid 120/4 (no fill). Stat tiles AdaptiveGrid 170/5. Gauges AdaptiveGrid 130/8. Charts AdaptiveGrid 340/3. Details AdaptiveGrid 340/4. Header actions wrap under 720 px.

---

## Models

**Source:** `Pages/ModelsPage.cs`

**Purpose:** the model list in `models.ini`: status, load and unload, edit, duplicate, remove, and add from a file or Hugging Face.

**Header actions:**

| Button | Does |
|---|---|
| **Add model** | File picker (`.gguf`). Reads the header with `GgufReader.Read`; on error shows **This file could not be read**. If the file is a projector, shows **This is a projector file** and stops. Otherwise builds a preset with `ModelFactory.FromGguf` (name = `ModelFactory.UniqueName(basename-filetype)`, projector from `ModelFactory.FindMmproj`) and opens the **Model editor** as a new model. Nothing is saved yet. |
| **Hugging Face** | Navigates to Hugging Face. |
| **Options for all models** | Opens the Model editor for the `[*]` globals. |
| **Open models.ini** | Opens `PresetStore.Path` with the shell. |
| **Reload list** | `PresetStore.Load()`, `RouterClient.GetModelsAsync(reload: true)`, `App.RefreshModelsAsync()`, toast **Model list reloaded**. |

### Widgets

- **Info bar** **The model server is not running** / "Start it on the dashboard to load models. You can still add and edit models." Open while `ServerManager.State` is not Running.
- **Empty state** (full row): **No models yet**, "Add a GGUF file from your disk, or download one from Hugging Face.", with **Add model** and **Hugging Face** buttons.
- **Model card**, one per preset:
  - Header: initial-letter badge, id, file name, status chip (**Loaded**, **Loading**, **Not loaded**, **Server off**).
  - Chips: context (`… ctx`), **{n} concurrent**, `KV <type>`, input types (**Text**, **Image**, **Video**, **Audio**; from the router, else text + image when an mmproj is set), quant and size (from the router), **Loads at start** when `load-on-startup` is set, **File missing** when the GGUF path does not exist.
  - Details: full model path, `mmproj: <file>` or **No projector (text only)**, and **temperature · top-p · top-k · presence** values.
  - Buttons (wrapping): **Load** (accent; disabled while the server is off) or **Unload** (when loaded or loading), **Edit**, **Duplicate**, **Try in the playground**, **Remove**.

### Card actions

| Action | Does | Confirmation |
|---|---|---|
| **Load** / **Unload** | `App.LoadModelAsync` / `App.UnloadModelAsync` | None |
| **Edit** | Opens `ModelEditorPage(name)` | None |
| **Duplicate** | Clones the preset as `UniqueName(<id>-copy)`, sets `load-on-startup = false`, saves `models.ini`, reloads the router list, opens the editor on the copy | None |
| **Try in the playground** | Opens `PlaygroundPage(name)` | None |
| **Remove** | Unloads the model if loaded (`RouterClient.UnloadAsync`), removes the preset, saves, reloads the router list, toast **'{id}' removed** / **The GGUF files were not deleted.** | **Remove this model?** "'{id}' is removed from the model list. Its files stay on disk." (danger button **Remove**) |

### Data and updates

`PresetStore` (`Load`, `Save`, `Models`, `Find`), `App.LastModels` (router `/models`), `RouterClient`. Subscribes to `App.ModelsChanged` (every 3 s poll); re-renders only when a signature of running state, preset values and statuses changes. `PresetStore.Load()` runs on every load of the page.

### Responsive

Cards AdaptiveGrid 380/4. Card buttons in a `VariableWrap`. Header actions wrap under 720 px.

---

## Model editor

**Source:** `Pages/ModelEditorPage.cs`

**Purpose:** a form for every `llama-server` option a preset can hold, generated from `ModelOptions.All` and grouped in expanders. Three modes:

| Mode | Opened from | Title | Subtitle |
|---|---|---|---|
| New | **Add model** | **Add a model** | "Every llama-server option for this model. Empty fields use the default from 'Options for all models' or llama.cpp." |
| Edit | **Edit**, **Duplicate** | **Edit {id}** | same |
| Globals | **Options for all models** | **Options for all models** | "Values in the [*] section of models.ini. Each model can override them. A server restart applies the changes." |

**Header actions:** **Save** (accent), **Save and load** (not in globals mode), **Cancel** (back to Models, no changes).

### Widgets

- **Error info bar** **Can't save yet** with the validation message.
- Top row (not in globals mode):
  - **Model id** text box with help "Clients send this as "model". Lowercase letters, digits, dots and dashes."
  - **Detected from the file** card (spans 2 columns): name, chips for architecture, **trained for {ctx}**, file size, **{n} layers**, quant type, size label, **MoE {n} experts, {k} active**, **{n} parts**, **Thinking template**, and the hint "The model was trained for {n} tokens…". Without a readable file: **Pick a GGUF file to see its details.** Refreshes when the **GGUF model file** path changes to an existing file.
- One expander per group in `ModelOptions.Groups`. **Model files** and **Context and concurrency** start expanded.

| Group | Options (key) |
|---|---|
| **Model files** | model, mmproj, alias, chat-template-file, jinja, lora |
| **Context and concurrency** | c, parallel, kv-unified, cache-type-k, cache-type-v, flash-attn, cache-reuse, ctx-checkpoints, swa-full, rope-scaling, rope-scale |
| **Hardware** | fit, fit-target, n-gpu-layers, device, split-mode, tensor-split, main-gpu, n-cpu-moe, cpu-moe, override-tensor, threads, threads-batch, batch-size, ubatch-size, load-mode, lazy-mode |
| **Sampling** | temp, top-p, top-k, min-p, presence-penalty, frequency-penalty, repeat-penalty, repeat-last-n, dry-multiplier, xtc-probability, seed, n-predict |
| **Reasoning** | reasoning-format, reasoning, reasoning-effort, reasoning-budget, reasoning-preserve, chat-template-kwargs |
| **Images, video and audio** | video-fps, video-ffmpeg-dir, image-min-tokens, image-max-tokens, mmproj-offload |
| **Serving** | load-on-startup, stop-timeout, timeout, slot-save-path, embeddings, rerank, pooling |
| **Speculative decoding** | model-draft, spec-type, spec-draft-n-max, spec-draft-n-min |
| **Advanced** | keep, context-shift, cont-batching, cache-ram, check-tensors |

In globals mode `model`, `mmproj`, `alias` and `load-on-startup` are hidden.

Each option is a small card with its `opt.<key>` label, the control and help text (plus **Default: {value}** when the catalog has one). Controls by kind:

- On/off and choice options: a combo box whose first item is **Default** (unset), then **On** / **Off** or the choices. An unknown stored value is added as an item.
- Numbers: a `NumberBox`; empty = unset, with the default as placeholder. The context length (`c`) also has preset buttons **32K**, **128K**, **256K**, **512K**, **1M**.
- Files: a path box with a browse button.
- Text: a text box.
- **Concurrent requests (slots)** carries a **Multi-user** chip.

- **Other options** card: free text, one `key = value` per line, for options not in the catalog. Lines starting with `;` or `#` are ignored.

### Save

Validation (not in globals mode), shown in the error bar:

- empty id → **Give the model an id.** (the id is cleaned with `ModelFactory.SafeName`);
- id used by another preset → **A model called '{id}' already exists.**;
- model path empty or missing → **Pick the model GGUF file; the current path does not exist.**;
- **Auto-fit to memory** = on together with **GPU layers** or **Tensor overrides** → the auto-fit message;
- an **Other options** line without `=` → **This line is not key = value: {line}**.

Then all set values are written in catalog order followed by the other options, and `PresetStore.Save()` runs (it writes a `.bak` first).

- **Globals:** toast **Options for all models saved** / **Restart the server to apply them.**, then **Restart the server now?** ("Loaded models unload and running requests stop…") with **Restart server** → `ServerManager.RestartAsync()`.
- **Model:** new presets are added to the list. If an existing loaded model was renamed, the old id is unloaded. `RouterClient.GetModelsAsync(reload: true)`. If the model was loaded, **Reload the model?** ("'{id}' is loaded with the old settings…") with **Reload now** unloads it and loads it again. Toast **'{id}' saved**. With **Save and load** (or **Reload now**), `App.LoadModelAsync(id)`.
- Finally `App.RefreshModelsAsync()` and navigation back to Models.

### Data and updates

`ModelOptions` (catalog), `PresetStore`, `GgufReader`, `ModelFactory`, `RouterClient`, `ServerManager`. No live subscriptions.

### Responsive

Top row AdaptiveGrid 320/4 (detected card spans 2). Each group's option grid AdaptiveGrid 280/4. Preset buttons wrap. Header actions wrap under 720 px.

---

## Hugging Face

**Source:** `Pages/HubPage.cs`

**Purpose:** search GGUF repos on Hugging Face, download a quant (with an optional projector) and add it to the model list.

**Header actions:** **Downloads folder** (creates and opens `HuggingFace.DownloadDir`), **Token** (navigates to Settings).

### Widgets

- **Search bar card**: search box (**Search models, e.g. qwen gguf, gemma, unsloth…**), sort box (**Most downloaded** (default), **Most liked**, **Recently updated**, **Trending**), busy ring, and the token status line: **No Hugging Face token set: …**, **Signed in to Hugging Face as {name}.** or **The token was refused ({reason}).** (from `HuggingFace.WhoAmIAsync`).
- **Capability legend** under the search bar: the coloured icons used on the cards, each with its name (**Vision**, **Audio**, **Video**, **Tools**, **Reasoning**, **MoE**, **MTP**, **Embeddings**, **Reranker**, **Code**, **Gated**).
- **Results** card (scrolls inside the card, max 980 px): one clickable card per repo with name, `author · updated ago`, chips for downloads (↓), likes (♥) and pipeline tag; then a row of pills: parameter count (e.g. `27B`, `25B-A4B` for MoE active size), trained context (e.g. `256K`) and the fit pill; then a row of capability icons with tooltips. Capabilities come from `ModelCaps.From(HfModel)`: tags, pipeline tag, name patterns and the chat template in the search results. **Nothing found.** or **Search failed:** with the error.
- **Fit pill** (`ModelFit`): **Fits GPU · {context}** (green), **GPU + RAM · {context}** (amber) or **Too large** (red). The estimate uses the preferred quant's bits per weight, the KV cache per token (from the GGUF header when known) and this PC's GPU memory (× 0.95) and RAM (minus 6 GB). The context shown is the largest that fits, in steps of 1024, up to the model's trained length or the default context in Settings; below 8192 the model is **Too large**. Tooltips explain each level.
- **Files** card: **Pick a model on the left to see its files.** until a repo is chosen; then **Reading {repo}…**, followed by:
  - **Hugging Face page** and, when the card names one, **Base model: {repo}** link buttons;
  - parameter, context and capability pills for the repo (refined with the GGUF header: MoE expert counts, MTP layers, context);
  - **This repo has no GGUF files.** when there are none;
  - options: **Projector (images and video)** (only when the repo has mmproj files; F16 preselected, else the first; **None (text only)**; help **F16 is the usual choice.**), **Model id (optional)** (placeholder **Default: repo name + quant**), **When finished** with **Add to the model list** (checked);
  - **Saving to {folder} · {free} free**;
  - **Quant** list (preferred quant preselected, ★ marks it) and a fit box for the selected quant: fit pill, `quant · size`, the level's explanation and **Needs about {0} GB: weights {1} GB + KV cache {2} GB at {3} context. This PC: {4} GB GPU memory, {5} GB RAM.** The first file's header is read with HTTP Range requests (8 MB, then 64 MB) to make the estimate exact; until then **Estimate: exact once the file's header is read.** is shown;
  - **Download** for the selected quant (disabled without enough free space). When the quant is **Too large**, it asks **{0} needs about {1} GB, more than this PC has. Download it anyway?** first;
  - **All quants and how they fit this PC**: every quant with its fit pill and size, scrolling inside the card (max 300 px). GGUF files under 50 MB (imatrix data, vocab-only files) are not listed;
  - **The repo could not be read:** with the error.
- **Model card** card: always shown for the selected repo. The README is fetched raw, its front matter removed, and rendered by `Markdown.Render` (headings, lists, code, tables, quotes, bold, inline code and http(s) links; HTML and images dropped). When the card is shorter than 1500 characters, the base model's card follows under **Base model: {0}**. Scrolls inside the card (max 560 px). **This repo has no model card.** when there is none.
- **Downloads** card: **No downloads yet.**, or per download: title (`repo · quant`), status chip (**Queued**, **Downloading**, **Adding to models**, **Done**, **Failed**, **Cancelled**), a **Cancel** icon button, a progress bar (red on failure) and a text line: **{done} of {total} · {speed} · {eta} left** while downloading, the error on failure, **Added to the models as '{id}'.** or the target folder when done.

### Actions

| Action | Does |
|---|---|
| Search (Enter) | `HuggingFace.SearchAsync(query, sort)` (40 results). Changing the sort re-runs the search when the box is not empty. On first load, searches `unsloth GGUF` if there are no results yet. |
| Click a result | `HuggingFace.FilesAsync(repo)`, then `HuggingFace.Variants` to group files into quants and projectors. |
| **Download** | `HuggingFace.Enqueue(repo, variant, mmproj, addToList, modelId)`, toast **Download started**. No confirmation. |
| **Cancel** | Cancels the download's token; state becomes **Cancelled**. No confirmation. |

Download behaviour (`HuggingFace.RunAsync`): queued and running downloads are saved to `data\downloads.json`; when **Resume interrupted downloads** is on, `HuggingFace.ResumePending()` restarts them 4 s after startup (toast **Resumed {0} download(s) from the last session.**) and they continue from their `.part` files.  target folder `<DownloadDir>\<owner>\<repo>`; fails when free space is below what is still needed + 1 GB; skips files already complete; resumes `.part` files with HTTP Range; retries network errors up to 5 times with growing delays; 401/403 fail with a message about gated repos and the token. When done and **Add to the model list** is on, `ModelFactory.ConfigureDownloadAsync` adds a preset (id = the given id or `<repo name>-<quant>`, made unique) with the model defaults and reloads the router list. Raises `download.done` / `download.failed` events.

### Data and updates

`HuggingFace` (static `Downloads` list for the session, `Progress` event), `ConfigStore.Current.HuggingFace` (token, folder, preferred quant), `DriveInfo` for free space, `Hardware.DetectAsync` for GPU memory and RAM. Subscribes to `HuggingFace.Progress` (raised about once a second per download and on state changes); bars and text lines are updated in place, a status chip is replaced only when its state changes, and a new download re-renders the list.

### Responsive

Two-column layout AdaptiveGrid 420/2 with `EqualRowHeights` off (results left, files, model card and downloads right; one column when narrow). Results AdaptiveGrid 300/4 with equal card heights. Download options AdaptiveGrid 220/3. Header actions wrap under 720 px.

---

## API Users

**Source:** `Pages/UsersPage.cs`

**Purpose:** who may use the server. Create users with generated or custom keys, edit permissions and limits, rotate, disable, delete, and open statistics.

**Header actions:** **New user** (accent), **Custom key**, **Usage** (navigates to Usage).

### Widgets

- **Warning bar**: **No API users yet** (no users) or **No enabled admin** (no enabled admin user). Not closable.
- **Filter bar**: **Filter by name** (matches name or description) and a kind box (**All kinds**, **Person**, **Agent**, **Service**).
- **User card**, sorted admins first, then by name:
  - avatar in the user's colour with a kind icon, name, description (or kind);
  - an on/off switch (tooltip "Enabled: the key works. Disabled: requests get HTTP 403.");
  - chips: **Admin** or **User**, **Custom key** (red), **Disabled**, **Expired**, **All models** or the allowed model ids, **{n}/min**, **{n} at once**;
  - **Requests this month**, **Tokens this month**, **Last used** (relative time);
  - when a quota is set: **{used} of {quota} tokens this month** and a meter;
  - **Key {preview} · created {date} · expires {date or never} · last IP {ip}**;
  - buttons: **Statistics** (accent), **Edit**, **New key**, **Delete**.
- **No user matches the filter.** when the filter hides everyone.

### Actions

| Action | Does | Confirmation |
|---|---|---|
| **New user** | User form **New API user** → `UsersStore.Create` (generated `msk-…` key), `user.created` event, then the key dialog | Form **Save** / **Cancel** |
| **Custom key** | Two dialogs (see below) → `UsersStore.CreateWithCustomKey`, `user.created` event | Risk acknowledgement |
| On/off switch | Sets `Enabled`, `UsersStore.Update`, toast **{name} enabled** / **{name} disabled** | None |
| **Statistics** | Opens `UsagePage(userId)` | None |
| **Edit** | User form **Edit {name}** on a copy → `UsersStore.Update`, toast **{name} saved** | Form **Save** / **Cancel** |
| **New key** | `UsersStore.Rotate` (new generated key; clears the custom-key flag), then the key dialog | **Replace the key?** "{name}'s current key stops working immediately…" (danger button **New key**) |
| **Delete** | `UsersStore.Delete`; with **Also delete this user's usage history** ticked, also `UsageDb.DeleteUser`. Toast **{name} deleted** | **Delete this user?** "{name}'s key stops working immediately." with the checkbox |

**User form** (`EditDialogAsync`, scrollable, max height 620): **Name**, **Kind**, **Description** (full row), **Role** (help "Admins can also load and unload models and read server internals."; locked to **Admin** with help **Custom keys always have full permissions.** for custom keys), **Expires** (date picker, placeholder **never**; stored as the end of that day), **Requests per minute**, **Requests at the same time**, **Monthly token quota** (each **0 = no limit**), **Color** (8 preset colours), **Allowed models** (full row: **All models**, or one checkbox per preset; the boxes are disabled while **All models** is ticked), **Notes** (full row). On **Save**: **Give the user a name.** or **Another user already has this name.** (case-insensitive) keep the dialog open with an error bar.

**Key dialog** (`Ui.ShowKeyOnceAsync`): title **API key for {name}**, warning **Copy it now** / "This is the only time the key is shown…", the key in a read-only box, **Copy**, and the only button **I saved the key**.

**Custom key flow:**

1. **Add a custom key**: red bar **Custom keys are less safe** with the lead text, four risk bullets, the recommendation, and the checkbox **I understand the risks and want to add a full-permission custom key**. **Continue** is enabled only while the box is ticked.
2. **Custom key details**: a **Key** password box (reveal on peek; help "At least 16 characters. Leading and trailing spaces are removed."), a strength meter (red < 0.5, amber < 0.8, green) and **About {bits} bits · {n} characters** (bits = length × log2(max(10, 20 × character classes)), score = bits ÷ 200), then the user form with kind **Service**, colour red and role **Admin**. Extra validation on **Save**: **The key needs at least 16 characters.**, **This key already belongs to another user.** Errors from the store show **The key could not be added**. No key dialog follows, since you typed the key.

### Data and updates

`UsersStore` (`All`, `Create`, `CreateWithCustomKey`, `Rotate`, `Update`, `Delete`, `Authenticate` for the in-use check), `UsageDb.Summaries` from the first of the month (month figures, read on every render), `UsageDb.DeleteUser`, `PresetStore.Models` (model checkboxes). Subscribes to `UsersStore.Changed`; also re-renders on filter changes. There is no timer: month figures refresh when the list re-renders.

### Responsive

Cards AdaptiveGrid 360/4. Month stats inside a card AdaptiveGrid 110/3. Form grid AdaptiveGrid 240/2 (description, models and notes full row). Buttons in a `VariableWrap`. Header actions wrap under 720 px.

---

## Usage

**Source:** `Pages/UsagePage.cs`

**Purpose:** requests and tokens for everyone (`UsagePage(null)`, from the menu) or for one API user (`UsagePage(userId)`, from **Statistics** or a **Per user** row).

Title: **Usage**, or **{name}: usage** with subtitle **{kind} · {role} · key {preview}**.

**Header actions:** **Back** (user view only; to API Users), range box, **Export CSV**, **Export JSON**, **Refresh**.

### Range

| Option | From | Bucket | Label format |
|---|---|---|---|
| **Last hour** | now − 1 h | 2 min | HH:mm |
| **Last 24 hours** | now − 24 h | 1 h | HH:mm |
| **Last 7 days** (default) | today − 6 days | 6 h | ddd HH:mm |
| **Last 30 days** | today − 29 days | 1 day | dd MMM |
| **Last 90 days** | today − 89 days | 3 days | dd MMM |
| **Last year** | today − 364 days | 7 days | dd MMM yy |

The end is always now + 1 minute.

### Widgets

| Widget | Shows |
|---|---|
| **Requests** tile | Total; sub **{n} per day**. |
| **Tokens** tile | Prompt + completion; sub **{p} prompt · {c} completion**. |
| **Average time** tile | Request-weighted average duration; sub **per request**. |
| **Errors** tile | Count; sub = error rate % or —. |
| **Active users** tile (all) | Users with records in the range; sub **of {n} users**. |
| **Last used** tile (user) | Relative last-used time; sub = last IP. |
| **Tokens over time** | Bar chart, **Prompt** and **Completion** per bucket. |
| **Requests over time** | Bar chart, **Successful** and **Errors** per bucket. |
| **Tokens by model** | Donut by model (empty model = **(no model)**); centre = total tokens. |
| **Tokens by user** (all) / **Requests by endpoint** (user) | Donut; centre = number of users, or total requests. |
| **Per user** (all only) | Table: **Name**, **Requests**, **Prompt**, **Completion**, **Errors**, **Average time**, **Last used**. Each row is a button that opens that user's page (if the user still exists). **No data for this period yet.** when empty. |
| **Recent requests** | Latest 60 rows: **Time**, **Name**, **Model**, **Endpoint**, HTTP, **Tokens**, **Duration**. Rows with status ≥ 400 have a red background and the error as tooltip. |

### Actions

| Action | Does |
|---|---|
| Range change, **Refresh** | `Load()` |
| **Export CSV** / **Export JSON** | Save dialog (default name `monah-usage-<user name or all>-yyyyMMdd`), then `UsageDb.ExportCsv` / `UsageDb.ExportJson` for the range and user. Toast **Saved** with the path, or **Export failed**. |

No confirmations.

### Data and updates

`UsageDb.Series`, `UsageDb.ByModel`, `UsageDb.ByEndpoint`, `UsageDb.Summaries`, `UsageDb.Recent(…, 60)`, `UsersStore.Get` / `All`. Loaded on page load, range change and **Refresh** only; no live events or timers. Failures show the toast **Usage could not be loaded**.

### Responsive

Tiles AdaptiveGrid 180/5. Charts AdaptiveGrid 420/2. Tables use star-sized columns and shrink with the card. Header actions (including the range box) wrap under 720 px.

---

## Playground

**Source:** `Pages/PlaygroundPage.cs`

**Purpose:** chat with any model directly on the router. Requests go to `ServerManager.InternalBase + /v1/chat/completions` with the internal key, so they skip API keys and are not recorded as user usage.

**Header action:** **New chat** (clears history, messages and stats; no confirmation).

### Widgets

- **Settings card**: **Model** (all presets; preselected: the model passed in, else the first loaded, else the first preset), **Reasoning effort** (**Model default**, off, low, high, xhigh), **Max output tokens** (16–262144, default 4096), **System prompt** (full row, placeholder **Optional instructions for the model**).
- **Messages** (scrolling, 260–640 px high): **Send a message to start. Images work with models that have a projector.** at first. User bubbles (accent, end-aligned, max 760 px; attachments listed with 📎). Model bubbles (full width) labelled with the model id, with a **Thinking** expander that appears when reasoning text arrives (header **Thinking ({n} characters)**).
- **Input card**: attachment chips (click to remove, tooltip **Remove attachment**), **Attach an image** button, the message box (**Message (Ctrl+Enter to send)**, 64–220 px), **Send** (accent) and **Stop**, and a stats line.

### Actions

| Action | Does |
|---|---|
| **Send** / Ctrl+Enter | Ignored when the text and attachments are empty, no model is chosen or a reply is running. If the server is not running: warning toast **The model server is not running**. Otherwise sends a streaming request with the system prompt, the history, `max_tokens`, `stream_options.include_usage` and `reasoning_effort` when set. Images are sent as `image_url` data URLs. |
| **Stop** | Cancels the stream; the partial answer is kept with **[stopped]** and added to the history. |
| **Attach an image** | Picker for PNG, JPG/JPEG, WebP, GIF, BMP; the file is base64-encoded. |

While waiting: **Waiting for the model (it may be loading)…**; while only reasoning arrives: **Thinking…**. The bubble updates at most every 60 ms and scrolls to the end. The stats line shows **≈ {n} tokens/s · {n} tokens** during streaming (chunks per second after the first token), and at the end the llama.cpp timings (**Prompt {n} tokens at {r} tok/s · answer {n} tokens at {r} tok/s**, or **{n} chunks**) followed by **first token {t} · total {t}**. An HTTP error shows `HTTP <code>: <body>` in red and removes the unsent user turn from the history.

### Data and updates

`PresetStore.Models`, `App.LastModels`, `ServerManager` (`State`, `InternalBase`, `InternalKey`), an `HttpClient` stream. The model list is filled on each `Loaded`. No timers.

### Responsive

Settings AdaptiveGrid 200/4 (system prompt full row). Input row is a 3-column grid (attach, box, buttons). Header actions wrap under 720 px.

---

## Agents

**Source:** `Pages/AgentsPage.cs`

**Purpose:** write Monah Server into coding agents' configs in one click, or show the values for manual setup. Each agent gets its own API user of kind `agent`.

**Header action:** **Config backups** (creates and opens `agents\backups`).

### Widgets

- **Models to offer** card: help text and one checkbox per preset (`id · context`), all ticked when the page loads. **No models configured** without presets.
- **Endpoint** card: SettingRow **Use the public URL** (help "On for agents on other machines; off uses http://127.0.0.1 on this PC.") bound to `Agents.UsePublicUrl` (saved at once; cards re-render), and the note **Configuring an agent creates (or replaces) its key. Files are backed up first.**
- **Agent cards** from `AgentConfigurator.Targets`: icon, name, **Automatic setup** or **Manual setup**, a chip **Installed** / **Not found** (`Detect()`: the agent's config folder or install folder exists), and the description.

Automatic cards (opencode, Codex CLI, pi, Claude Code, Continue) add: the config path; **Configured {date}** when `Agents.LastConfigured` has an entry; **Configure** (accent when installed) or **Create config** (when not found); **Open config** (opens the file, or its folder if missing); a status line.

Manual cards (Cursor, Antigravity, Any OpenAI client) add: **Base URL** (always the public URL for Cursor) and **Model id** (first selected model, else `monah`), each with **Copy**; **Create a key for {name}** (accent). **Any OpenAI client** also shows a read-only snippet from `AgentConfigurator.GenericSnippet` (PowerShell and bash variables and a `curl` test with `<your key>` placeholders).

### Actions

| Action | Does | Confirmation |
|---|---|---|
| **Configure** / **Create config** | `AgentConfigurator.ConfigureAsync(target, selectedModels, usePublic)`: rejects an empty selection (**Select at least one model.**), creates or rotates the agent user (`KeyFor`), backs up the file to `agents\backups\<file>.<timestamp>.bak`, writes the config, saves `LastConfigured`, raises `agent.configured`. Status line shows the result (green) or error (red). | **Configure {name}?** "{name} gets the models {ids} at {url}. A new key is created for it and written to {path}. The file is backed up first." |
| **Open config** | Opens the file or folder | None |
| **Create a key for {name}** | `AgentConfigurator.KeyFor` (rotates the existing agent user with that name, or creates one), then the key dialog | None |
| Copy | Copies the value, toast **Copied to the clipboard** | None |

What each automatic target writes:

| Target | File | Content |
|---|---|---|
| opencode | `~/.config/opencode/opencode.jsonc` or `.json` | Provider `monah-server` (`@ai-sdk/openai-compatible`) with base URL, key, and per model: tool calls, reasoning, attachments when image input exists, modalities, context and output limits, and effort variants off/low/high/xhigh. |
| Codex CLI | `~/.codex/config.toml` | A managed block (`# >>> monah-server …` to `# <<< monah-server <<<`, replaced on each run): `[model_providers.monah]` with `wire_api = "responses"` and `env_key = "MONAH_CODEX_API_KEY"`, and a profile per model (`monah` for the first, `monah-<id>` for the rest). Sets the user environment variable `MONAH_CODEX_API_KEY`. Fails with **config.toml already has a [model_providers.monah] section outside the Monah block…** if one exists outside the block. |
| pi | `~/.pi/agent/models.json` | Provider `monah-server` (`openai-completions`) with per-model input types, context, max tokens and a thinking-level map. |
| Claude Code | `%USERPROFILE%\MonahServer\agents\claude-monah.cmd` | A launcher that sets `ANTHROPIC_BASE_URL` (URL without `/v1`), the key, the model for all model slots and timeouts, then runs `claude`. Adds the folder to the user PATH. |
| Continue | `~/.continue/config.yaml` | A managed block of models under `models:` (provider openai, base URL, key, roles, context length). |

Context per model (`SelectedModels`): the preset's context divided by its slots (not divided when `kv-unified = true`); if the preset has no context, the router's value, else 131072. Inputs come from the router, else text + image when an mmproj is set.

### Data and updates

`PresetStore`, `App.LastModels`, `ConfigStore.Current.Agents`, `ConfigStore.Current.Network`, `AgentConfigurator`, `UsersStore` (through `KeyFor`). Rendered on `Loaded` and when the public-URL switch changes. No timers.

### Responsive

Options AdaptiveGrid 320/2. Agent cards AdaptiveGrid 360/3. **Use the public URL** is a SettingRow (stacks under 460 px). Card buttons in a `VariableWrap`. Header actions wrap under 720 px.

---

## Integrations

**Source:** `Pages/IntegrationsPage.cs`

**Purpose:** connect ComfyUI and choose the speech providers; install and try local speech models.

**Header action:** **Save** (accent) applies every field to `ConfigStore.Current.Integrations` and shows **Saved**. Test buttons save first.

### Widgets

**Image generation** card (`ImageGenConfig`):

- connection line from `ComfyService`: **ComfyUI {version} connected at {url} · {GPU}**, **ComfyUI Desktop found (…) but not running**, or **ComfyUI was not found on this PC**;
- **Provider**: **ComfyUI**, **Custom OpenAI-compatible**, **Off**;
- ComfyUI: **Find ComfyUI automatically**, **Start ComfyUI when needed**, **Download missing models** (toggles), **ComfyUI address**, **ComfyUI Desktop program** (path box, empty = auto), **Default image model**, **Default image edit model**, **Default 3D model** (combos of served workflows, or **First available**), **Job timeout (minutes)**, **Wait for downloads (minutes)**;
- Custom: **Base URL**, **API key**;
- buttons **Test connection**, **Start ComfyUI**, **Open ComfyUI**.

**Speech to text** and **Text to speech** cards (`SpeechConfig`): **Provider** (**Local models (this PC)**, whisper.cpp server for speech to text, **OpenAI-compatible server**, **Off**); for local: **Default model**, **Language** or **Voice**; for remote: **Address**, **Model**, **API key**; **Test connection**.

**Speech models** card:

- settings: **Models folder**, **CPU threads per model**, **Requests at once per model**, **Unload after idle (seconds)**, **Longest audio (minutes)**, ffmpeg status;
- **Installed** list with type, size, languages and a delete button (confirm **Delete speech model**);
- **Catalog** grouped by type, each with **Download** and the download progress;
- a repo box (**owner/repo on Hugging Face (sherpa-onnx format)**), **Search Hugging Face** (results replace the catalog; **Back to the catalog**) and **Download repo**.

**Try it** card: **Transcribe a file** (**Choose audio…**, **Translate to English**, result text with duration and time) and **Speak text** (text, voice, **Speed**, **Speak** plays through a `MediaPlayer`, **Save WAV**). Both call `SpeechService` directly, like the API.

**OpenAI-compatible endpoints** card: the endpoint list.

### Actions

| Action | Calls | Result |
|---|---|---|
| **Test connection** (image) | `Integrations.TestAsync("image")` | **Connected to ComfyUI {version} · {n} checkpoints**, `HTTP <code>` for a custom endpoint, or the error. |
| **Start ComfyUI** | `ComfyService.EnsureRunningAsync` | Starts ComfyUI Desktop and waits until it answers. |
| **Download** / **Download repo** | `SpeechService.InstallAsync` | Downloads through the shared download queue (also shown on the Hugging Face page). |
| **Transcribe** / **Speak** | `SpeechService.TranscribeAsync` / `SynthesizeAsync` | Shows text or plays audio, with timing. |

Key boxes: a typed value replaces the stored `Secret`; an empty box keeps it.

### Data and updates

`ConfigStore.Current.Integrations`, `ComfyService.StatusChanged`, `SpeechService.Changed`, `HuggingFace` download events.

### Responsive

Cards in an AdaptiveGrid (420 px columns, up to 3). Buttons and toggles in `VariableWrap`s.

---

## Workflows

**Source:** `Pages/WorkflowsPage.cs` (`new WorkflowsPage(task)`; the menu sub-items pass the task).

**Purpose:** choose which ComfyUI workflows are served as models on the API, check and download their model files, and test them.

### Widgets

- **Type** filter: All, Image, Image edit, 3D, Video, Audio (pre-selected from the menu item).
- **Served workflows** card, one row per served workflow of the type:
  - title, type and model status (**Checking models…**, **All model files present**, **{n} of {m} model files missing**, **This workflow lists no model files.**), with each file **present** or **missing**;
  - **Model id** (what clients send as `model`), **Steps** (0 = the workflow's own), **Type**, **Served** toggle;
  - buttons **Download models**, **Test**, **Delete** (confirm **Stop serving workflow**; model files stay in ComfyUI).
- **ComfyUI template library**: search box (**Search templates, models, tags**), **Hide paid API templates** toggle, count, and a grid of template cards with thumbnail, title, type, a **Paid API** tag, and **Serve on the API** (or **Served as {id}**).
- **Add workflow file** (header): a ComfyUI workflow `.json` (UI or API format).
- Note: **Missing model files are downloaded through ComfyUI…** when automatic download is on.

### Actions

| Action | Result |
|---|---|
| **Serve on the API** | Fetches the template, converts it to API format, detects its type, model files and prompt/size/seed inputs, and adds it to `Integrations.Workflows`. Toast **Workflow added**. |
| **Download models** | Queues the missing files into ComfyUI's model folders. Toast **Download started**. |
| **Test** | Dialog with **Prompt** (and **Choose image…** for edit and 3D), **Run**; shows **Running in ComfyUI… (models may download first)**, then the result (image preview or **Open** for other files). For 3D without an image, it first makes one with the default image workflow. |

### Data and updates

`ConfigStore.Current.Integrations.Workflows`, `ComfyService` (templates from ComfyUI's `/templates` index), `ComfyModels` (file checks and downloads).

### Responsive

Served rows and template cards in AdaptiveGrids; template thumbnails keep their aspect ratio.

---

## Resources

**Source:** `Pages/ResourcesPage.cs`

**Purpose:** see and control how GPU memory is shared between llama.cpp models, ComfyUI jobs and speech models (`ResourceManager`).

### Widgets

- **GPU memory** card: one bar per GPU, **{used} used of {total} · {free} free**, and a summary line (**{free} free · policy: {policy}**, the running job, **{n} job(s) waiting**).
- **Policy** card: **Memory policy** (**Smart**, **One at a time**, **Manual**), **Keep free (MiB)**, **Idle after (seconds)**, **ComfyUI job estimate (MiB)**, **Queue timeout (seconds)**, **ComfyUI jobs at once**, **Models loaded at once**, and toggles **Reload models after a job**, **Free ComfyUI memory for models**, **Load models on request**.
- **Models and workloads** card: every LLM, ComfyUI workflow and speech model with its kind, footprint (**measured**, **estimated** or **by you**), state, usage line, **Pin** toggle and **Load**/**Unload**.
- **Decisions** card: the resource manager's log (loads, unloads and why, jobs with their peak).

Header actions: **Free idle memory**, **Re-measure footprints**.

### Data and updates

`ResourceManager` (state and decision events), `SystemMonitor` GPU samples every second. Settings save to `ConfigStore.Current.Resources`.

### Responsive

Cards AdaptiveGrid; GPU bars stack on narrow widths.

---

## Help & About

**Source:** `Pages/HelpPage.cs`

### Widgets

- **Brand card**: the 72Nation crest and lockup (dark or light version by theme), **Monah Server {version}**, **Developed by Andre Ross · 72Nation LLC**, the tagline, and buttons **72nation.com**, **GitHub** (github.com/ross-sec), **Hugging Face** (huggingface.co/ross-dev) and **Email support** (ross@72nation.com; the message is pre-filled with app, llama.cpp and Windows versions and the GPUs, never keys).
- **Updates** card (`UpdateService`): one row per component (Monah Server, llama.cpp, ffmpeg, NVIDIA driver, ComfyUI Desktop, speech runtime) with installed and newest version, state (**Up to date**, **Update available**, **Missing**, **Installing**, **Failed**, **Action needed**), and **Install**/**Update**/**Skip this version** or a link; **Check now**, **Install updates**, **Last checked …**.
- **Update settings** card: **Check for updates**, **Check every (hours)**, **Install app updates automatically**, **Watch for new releases every (minutes)** (0–1440, default 5: a quick check of the release feed with its ETag; a new release installs at once when app updates install automatically, or at the next watch when busy), **Channel**, **Update llama.cpp automatically**, **llama.cpp build**, **Update ffmpeg automatically**, **Only when idle**, **Release feed (GitHub owner/repo)**.
- **This PC**: Windows, CPU threads, RAM, GPUs, NVIDIA driver, **Best llama.cpp build**.
- **Documentation**: the guides installed with the app (`docs\*.md`), plus **Open the data folder** and **Open the logs folder**.
- **Keyboard shortcuts** and **Open-source software** (llama.cpp, sherpa-onnx, ComfyUI, ffmpeg, Windows App SDK, …).

### Data and updates

`UpdateService.Changed`, `Hardware.DetectAsync()` (once), `ConfigStore.Current.Updates`.

---

## Logs

**Source:** `Pages/LogsPage.cs`

**Purpose:** live view of everything the app, the gateway and `llama-server` write.

**Header actions:**

| Button | Does |
|---|---|
| **Copy** | Copies the filtered lines (`HH:mm:ss TAG [source] message`) from `AppLog.Snapshot()`; toast **Copied to the clipboard**. |
| **Export** | Save dialog (`monah-log-yyyyMMdd-HHmm.log`), writes the filtered lines, toast **Saved**. |
| **Clear view** | `AppLog.Clear()` empties the in-memory ring (shared by the whole app), then reloads. Log files are not touched. No confirmation. |
| **Log folder** | Opens `logs\`. |

### Widgets

- **Filter card**: **Search the log** (case-insensitive substring of the message), level box (**All levels**, **Info and above** (default), **Warnings and errors**, **Errors only**), source box (**All sources**, llama-server = `llama`, **Gateway** = `gateway`, **Model server** = `server`, app = `app`; other internal sources such as `users`, `hf`, `models`, `agents`, `usage` appear only under **All sources**), **Follow** switch (on) and **{n} lines**.
- **Log view**: monospaced, selectable, always left-to-right. Each line: time (muted), level tag `DBG`/`INF`/`WRN`/`ERR` (muted/green/amber/red), `[source]` (accent; llama lines in the second accent), message (red for errors). Height = page height − 260 px, at least 300 px.

### Data and updates

`AppLog` (`Snapshot`, ring of 5000 entries; `Written` event; `LevelTag`; `Clear`), `Paths.LogDir`. On load and on any filter change, the view is rebuilt from the last 1500 matching entries. New entries from `AppLog.Written` are queued and flushed by a 400 ms `DispatcherTimer`; the view keeps at most 2000 lines. With **Follow** on, it scrolls to the end after each reload and flush. The timer runs only while the page is loaded.

llama-server lines are classified by `AppLog.Server` from their level letter (`W`, `E`, `D`) or an `error` prefix. Files are written to `logs\monah-YYYYMMDD.log`.

### Responsive

Filters AdaptiveGrid 200/4. Header actions wrap under 720 px.

---

## Settings

**Source:** `Pages/SettingsPage.cs`

**Purpose:** every option in `config\monah.json`, in sections.

**Header actions:** **Open config file** (`Paths.ConfigFile`), **Data folder** (`Paths.DataDir`).

### Common behaviour

- A `SelectorBar` (horizontally scrollable) picks the section: **General**, **Appearance**, **Personalization**, **Network and security**, **Server**, **Hardware**, **Model defaults**, **Notifications**, **Hugging Face**, **Data and backup**, **About**. The last section shown is remembered while the app runs.
- Each section is an AdaptiveGrid 520/2 with `EqualRowHeights` off. Groups are cards of SettingRows separated by dividers; rows stack under 460 px.
- Saving: switches, numbers, choices and path boxes save on change; text boxes save when they lose focus (only if changed). All go through `ConfigStore.Save()`.
- Options marked "restart" below open the **Restart needed** banner ("Some changes apply after the server and gateway restart."). Its **Apply and restart** button calls `App.RestartAllAsync()` (`GatewayHost.StartAsync`, then `ServerManager.RestartAsync`) and shows **Server and gateway restarted**.

### General

| Group | Row | Setting | Notes |
|---|---|---|---|
| **General** | **Start with Windows** | `Autostart.Set`, `General.StartWithWindows` | Writes the per-user Run key with `--tray`. Shows the real Run-key state. |
| | **Start hidden in the tray** | `General.StartMinimizedToTray` | Applies when launched with `--tray`. |
| | **Start the server with the app** | `General.StartServerOnLaunch` | |
| | **Restart after a crash** | `General.AutoRestartServer` | |
| **Window** | **Close button hides to the tray** | `General.CloseToTray` | |
| | **Ask before exiting** | `General.ConfirmExit` | |
| | **Your name** | `General.AdminName` | Text. |

### Appearance

- **Theme** card (full row): one button card per `ThemeService.Themes` entry, painted in the theme's background with its name and five colour dots; the selected one has an accent border. Click: saves `Appearance.Theme`, `MainWindow.ApplyAppearance()`, redraws the section. Theme cards: AdaptiveGrid 170/8.
- **Look**: **Accent color** (**Theme accent**, Indigo, Blue, Cyan, Emerald, Amber, Red, Pink, Violet → `Appearance.AccentOverride`, applied at once); **Mica background** (`Appearance.UseMica`, applied at once; used only by themes that support Mica: System, Light, Dark).
- **Language**: **Language** (`English (English)`, `עברית (Hebrew)`) → `Appearance.Language` and `Loc.Load`, which re-renders the shell and current page.

### Personalization

- **Interface size** card (full row): current value in %, **Ctrl + plus / minus to change, Ctrl + 0 to reset**, a slider 60–150 (step 5, ticks every 10) and preset buttons **Compact · 80%**, **Default · 90%**, **Comfortable · 100%**, **Large · 115%** (the current one is accent). Moving the slider saves `Appearance.UiScale` and calls `MainWindow.ApplyZoom()` at once.
- **Layout**: **Content width** (**Full window**, 1200, 1400, 1600, 1920 px → `Appearance.MaxContentWidth`; re-navigates to Settings to apply); **Chart height (px)** (80–400, step 10 → `Appearance.ChartHeight`; used when the dashboard is next created).
- **Dashboard sections**: description and one switch per section: **Server status**, **Endpoints**, **Stat tiles**, **Live hardware gauges**, **Live charts**, **GPUs, models, latest requests and disks** (`Appearance.DashboardHidden`). Applies the next time the dashboard opens.

### Network and security

| Group | Row | Setting | Restart |
|---|---|---|---|
| **Gateway** | **Listen on** (**All addresses (0.0.0.0)** / **This PC only (127.0.0.1)**) | `Network.Host` | yes |
| | **Public port** (1–65535) | `Network.Port` | yes |
| | **Public URL** | `Network.PublicUrl` | |
| | **Allowed web origins (CORS)** | `Network.CorsOrigins` | |
| **Security** | **Require an API key** | `Network.RequireApiKey` | Turning off asks **Allow requests without a key?** (danger **Allow without a key**); cancelling redraws the section with the switch back on. |
| | **Trust X-Forwarded-For** | `Network.TrustForwardedHeaders` | |
| | **Serve llama.cpp's web UI** | `Network.ExposeWebUi` | |
| | **Firewall: local network only** | `Network.LanOnlyFirewall` | |
| | **Windows firewall rule** | **Create or update rule** → `Autostart.ApplyFirewallRule(port, lanOnly)` (asks for admin rights). Status: **The firewall rule exists.**, **No firewall rule yet.** (`Autostart.FirewallRuleExists`), or **The rule was not created (cancelled or no admin rights).** | |
| **Limits** | **Max request size (MB)** (1–4096) | `Network.MaxRequestBodyMB` | yes |
| | **Request timeout (minutes)** (1–1440) | `Network.RequestTimeoutMinutes` | |
| **Compatibility** | **Reasoning-effort aliases** | `Network.ReasoningEffortAliases`, one `key = value` per line, saved on leaving the box | |

### Server

| Group | Row | Setting | Restart |
|---|---|---|---|
| **Server** | **llama-server.exe** (path, `.exe`) | `Server.LlamaServerPath` | yes |
| | **Model list (models.ini)** (path, `.ini`) | `Server.PresetPath`; also sets `PresetStore.Path` and reloads it | yes |
| | **Internal port** | `Server.InternalPort` | yes |
| | **Extra arguments** | `Server.ExtraArgs` | yes |
| **Model router** | **Models loaded at once** (1–16) | `Server.ModelsMax` | yes |
| | **Unload after idle (minutes)** (0–10080) | `Server.IdleUnloadSeconds` (× 60) | yes |
| | **Load models on request** | `Server.Autoload` | yes |
| | **Memory margin (MiB)** (step 256) | `Server.ModelsMemoryMarginMiB` | yes |
| | **Prometheus metrics** | `Server.EnableMetrics` | yes |
| | **llama-server log detail** (0–4) | `Server.LogVerbosity` | yes |
| | **Crash restarts per 10 minutes** (0–50) | `Server.RestartLimitPer10Min` | |

**Current llama-server command** card (full row): read-only `ServerManager.LastCommandLine` and **Process id: {pid}**. It is read when the section is drawn.

### Hardware

- **Automatic GPU placement** in Settings → Hardware is on by default. Restart the model server after changing it. Manual placement takes precedence. The switch also controls GPU selection when Monah starts a supported local ComfyUI Desktop session.
- **GPUs**: one line per GPU from `SystemMonitor.Gpus` (`CUDAn · name · N GB`) or **No NVIDIA GPU found…**; **Devices**, **Free VRAM per GPU (MiB)**, **Tensor split** (text).
- **CPU**: `CpuName · N threads · N GB RAM`; **CPU threads** (−1 = automatic).
- **Alerts and monitoring**: **GPU temperature alert (°C)** (50–110, `Hardware.GpuTempWarnC`), **VRAM alert (%)** (50–100, `Hardware.VramWarnPercent`), **Sample every (ms)** (250–10000, step 250, `Monitoring.SampleIntervalMs`, restart), **Chart history (minutes)** (1–120, `Monitoring.HistoryMinutes`, restart).

**Devices**, **Free VRAM per GPU (MiB)**, **Tensor split** and **CPU threads** are written to the `[*]` section of `models.ini` (keys `device`, `fit-target`, `tensor-split`, `threads`; an empty value or −1 removes the key) and open the restart banner. **Free VRAM per GPU** is also stored in `Hardware.FitTargetMiB`.

`SystemMonitor` reads the sample interval and history length when the app starts, so those two take full effect after the app is restarted. The alert thresholds are read on every sample (`gpu.hot` at most every 10 minutes, `vram.full` at most every 30 minutes).

### Model defaults

Values used by `ModelFactory.FromGguf` when a model is added (from disk or Hugging Face). Existing models are not changed.

- **New models: context**: **Context length** (0–4194304, step 4096; capped at the model's trained length), **Concurrent requests** (1–64; above 1, new models also get **Unified KV cache** so each request can use the full context), **K cache type** and **V cache type** (f16, bf16, q8_0, q5_1, q5_0, q4_1, q4_0).
- **New models: sampling**: **Temperature**, **Top-p**, **Top-k**, **Min-p**, **Presence penalty**, **Repeat penalty**, and buttons **Use Qwen thinking values** (1.0 / 0.95 / 20 / 0 / 0 / 1.0) and **Use Qwen instruct values** (0.7 / 0.8 / 20 / 0 / 1.5 / 1.0), which save and redraw the section.
- **New models: media**: **Video frames per second**, **ffmpeg folder** (folder path). These are set only on models with a projector; the ffmpeg folder only if it exists.

### Notifications

- **Notifications**: **In-app toasts** (`Notifications.InApp`; off also suppresses direct feedback toasts), **Windows notifications** (`Notifications.Windows`), **Notification sound** (`Notifications.Sounds`; off mutes Windows notifications), **Toast duration (seconds)** (2–60), and buttons **Show a test toast** (`Notifier.Show`) and **Show a Windows notification** (`Notifier.ShowWindows`).
- **Events**: one row per `Notifier.EventKeys` entry with its title and description and a choice of **In app and Windows**, **In app only**, **Windows only**, **Off** (`Notifications.Events`).

| Event | Default |
|---|---|
| **Server started**, **Server stopped** | In app only |
| **Server crashed** | In app and Windows |
| **Model loaded** | In app and Windows |
| **Model unloaded** | In app only |
| **Model failed** | In app and Windows |
| **Download finished**, **Download failed** | In app and Windows |
| **GPU is hot** | In app and Windows |
| **VRAM almost full** | In app only |
| **Rejected request** | In app only |
| **API user created** | In app only |
| **Token quota reached** | In app and Windows |
| **Agent configured** | In app only |

### Hugging Face

- **Access token** password box (placeholder **Saved (encrypted). Type to replace.** or `hf_…`).
- **Save** (accent): stores a typed token in `HuggingFace.Token` (DPAPI) and clears the box, then checks it with `HuggingFace.WhoAmIAsync()` and shows **Signed in to Hugging Face as {name}.** or **The token was refused ({reason}).** **Remove token** clears it and shows the no-token message. No confirmations.
- **Download folder** (folder path, `HuggingFace.DownloadDir`), **Preferred quant** (`HuggingFace.PreferredQuant`).

### Data and backup

**Retention**: **Keep log files (days)**, **Keep usage history (days)** (both 1–3650), **Usage database: {rows} requests · {size}** (`UsageDb.Stats`), and:

| Button | Does | Confirmation |
|---|---|---|
| **Clean up now** | `UsageDb.Prune(usageDays)` and `AppLog.PruneFiles(logDays)`; toast **Removed {n} old usage rows**; redraws. | None |
| **Delete all usage** | Deletes every usage row (`UsageDb.Prune(-1)`); redraws. | **Delete all usage history?** (danger **Delete**) |

The same retention is also applied at every app start.

**Backup and restore**: description, checkboxes **Settings**, **API users**, **Model list** (on), **Usage history**, **Log files** (off), and:

| Button | Does | Confirmation |
|---|---|---|
| **Create backup** | Save dialog (`monah-backup-yyyyMMdd-HHmm.monahbackup`), `Backup.Create` with the ticked parts (zip with `config/monah.json`, `config/users.json`, `models.ini`, `data/usage.db` via `VACUUM INTO`, `logs/*.log`, and `manifest.json`). Toast **Backup saved** or **Backup failed**. | None |
| **Restore backup** | Picker (`.monahbackup`, `.zip`), then `Backup.Restore`: saves `backups\before-restore-<time>.monahbackup` (settings, users, models), rejects files without `manifest.json`, extracts settings, users, model list and usage history when present (not logs), reloads config and users. Then reloads `PresetStore`, the language and the appearance, and calls `App.RestartAllAsync()`. Toast **Restored** with the parts, or **Restore failed**. | **Restore this backup?** (danger **Restore backup**) |
| **Export settings as JSON** | Save dialog (`monah-config.json`), writes `ConfigStore.Export()`; toast **Backup saved**. | None |

**Reset**: description and **Reset settings**: saves `backups\before-reset-<time>.monahbackup`, replaces the config with defaults (`ConfigStore.Import("{}")`) but keeps `Server.PresetPath`, saves, reloads language and appearance, opens the restart banner and redraws. Confirmation **Reset all settings?** (danger **Reset settings**).

### About

Full-row card: logo, **Monah Server**, **Version {n}**, the description, `.NET <version> · Windows App SDK · <OS>`, **Data folder: {path}**, and buttons **Documentation** (opens `Desktop\MonahServer\docs`) and **llama.cpp** (opens the GitHub repo).

### Data and updates

`ConfigStore` (`Current`, `Save`, `Export`, `Import`), `Autostart`, `ThemeService`, `Loc`, `PresetStore.Globals`, `SystemMonitor` (GPU and CPU facts), `ServerManager` (command line, pid), `HuggingFace`, `UsageDb`, `AppLog`, `Backup`, `Notifier`. Sections are built when selected; there are no live subscriptions, so values such as the command line or database size are as of the moment the section was drawn.

### Responsive

Section grid AdaptiveGrid 520/2 (one column under about 1056 px of body width); full-row cards span both. Theme cards AdaptiveGrid 170/8. All rows are SettingRows (stack under 460 px). Button groups use `VariableWrap`. The section bar scrolls horizontally when it does not fit. Header actions wrap under 720 px.
