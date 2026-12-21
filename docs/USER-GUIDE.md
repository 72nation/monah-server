# Monah Server user guide

Monah Server is a Windows control center for llama.cpp. It runs `llama-server` in router mode on a loopback port (127.0.0.1:8505 by default) and puts its own authenticated, OpenAI-compatible gateway in front of it (0.0.0.0:8504 by default). Clients call the gateway with an API key; the gateway checks the key, applies the user's limits, records usage and forwards the request to the router.

This guide is organised by task. For a page-by-page reference of every card and button, see [PAGES.md](PAGES.md).

All data lives in `%USERPROFILE%\MonahServer`:

| Path | Contents |
|---|---|
| `config\monah.json` | All settings. Secrets inside are encrypted for your Windows account (DPAPI). |
| `config\users.json` | API users. Keys are stored only as SHA-256 hashes. |
| `models.ini` | The model list (llama.cpp router presets). The path can be changed in Settings. |
| `data\usage.db` | Usage history (SQLite). |
| `logs\monah-YYYYMMDD.log` | One log file per day. |
| `backups\` | Automatic safety backups made before a restore or a settings reset. |
| `agents\` | The `claude-monah.cmd` launcher and `agents\backups\` (copies of agent configs made before each change). |

---

## 1. First start

1. Start Monah Server. Only one copy runs at a time: starting it again brings the existing window to the front.
2. With the default settings the gateway starts at once, and the model server starts too (**Start the server with the app** is on).
3. Go to **API Users** and create a user for yourself with **New user**. Set **Role** to **Admin**. Copy the key from the dialog (it looks like `msk-…`) and click **I saved the key**. The key is never shown again.
4. Go to **Models** and add a model, either with **Add model** (a GGUF file on disk) or from **Hugging Face**.
5. Load the model with **Load**, or just send a request: with **Load models on request** on, the router loads a model when a client asks for it.
6. Try it in **Playground**, or point a client at the endpoint shown on the **Dashboard** under **Endpoints**.

Until at least one API user exists, nobody can call the server (with **Require an API key** on, which is the default). The **API Users** page shows a **No API users yet** warning in that case, and the log records the same.

---

## 2. The window, the tray and notifications

### Title bar

The title bar shows the app icon, the name and a status pill. The pill has a coloured dot and the model server state: **Running** (green), **Starting…** or **Stopping…** (amber), **Error** (red) or **Stopped** (grey). If the gateway is not listening, `· gateway not listening` is added.

On the right are these buttons:

- **Downloads**: a progress bar and percentage for all running Hugging Face downloads, updated live. Click it for
  the list of downloads with their progress, or **Open Hugging Face**.
- **Updates**: appears only when an update is available (with a dot) or installing (with a live progress bar and
  percentage). Click it to see the new versions and **Update** or **Skip** each one.
- **Language**: a menu of available languages (English, עברית).
- **Theme**: a menu of all themes.
- **Notifications** (bell): the notification center. A badge shows the number of unread notifications.

### Navigation

The menu lists **Dashboard**, **Models**, **Hugging Face**, **API Users**, **Usage**, **Playground**, **Agents**, **Integrations** and **Logs**, with **Settings** at the bottom. As the window narrows, the menu changes from a full left pane (1100 px and wider) to an icon strip (640 px and wider) to a hamburger button (narrower). The window cannot be made smaller than 440 × 520 px.

Every page has a title, a subtitle and action buttons on the right. When the page header is narrower than 720 px, the buttons wrap below the title.

### Closing and exiting

- With **Close button hides to the tray** on (the default), the close button hides the window. Monah Server keeps serving. The first time this happens in a session, Windows shows the balloon **Monah Server is still running**.
- With it off, the close button exits the app. If **Ask before exiting** is on, you are asked **Exit Monah Server?** first.
- Exiting stops the gateway and `llama-server`. Clients cannot connect until you start the app again.

### Tray icon

Left-click the tray icon to open the window. Hovering shows the server state, the gateway port and the loaded models. Right-click for the menu:

| Item | What it does |
|---|---|
| **Open Monah Server** | Shows the window. |
| **Server**: state | Information only. |
| **Gateway**: `:port` or **Stopped** | Information only. |
| **Start server** / **Restart server** / **Stop server** | Controls `llama-server`. Only the ones that make sense are enabled. |
| **Models** | One submenu per model with its status, and **Load** / **Unload**. Disabled while the server is off. |
| **Go to** | Opens the window on any page. |
| **Copy public endpoint** / **Copy local endpoint** | Copies the public URL or `http://127.0.0.1:<port>/v1`. |
| **Open data folder** | Opens `%USERPROFILE%\MonahServer`. |
| **Start with Windows** | Toggles autostart (checked when on). |
| **Exit (stops the server)** | Exits at once, without a confirmation. |

### Toasts and Windows notifications

Monah Server reports events in two ways:

- **In-app toasts**: cards in the bottom corner of the window. At most four are shown; each closes after **Toast duration (seconds)** (errors stay 4 seconds longer) or when you click its close button. Toasts appear only while the window is visible.
- **Windows notifications**: shown even when the window is hidden. Clicking one opens the window.

Each event type (server started, model loaded, download failed, rejected request and so on) can go to **In app and Windows**, **In app only**, **Windows only** or **Off**. Set this in **Settings** > **Notifications** > **Events**. The same event with the same text is shown at most once a minute.

Short confirmations such as **Copied to the clipboard** or **Saved** are toasts only and are not kept.

### Notification center

Click the bell to see the event history (newest first, up to 80 shown; the app keeps the last 300). Events set to **Off** are still recorded here. The header buttons are **Mark all as read**, **Clear all** and **Settings**. Closing the panel marks everything as read.

---

## 3. Adding a model

A model is one entry (a preset) in `models.ini`. Clients choose it by its **Model id**.

### From a file on disk

1. Go to **Models** and click **Add model**.
2. Pick a `.gguf` file. For a split model, pick the first part (`…-00001-of-0000N.gguf`).
3. Monah Server reads the file header. If the file is a projector (`mmproj`), it tells you **This is a projector file** and stops: pick the model file instead. Its projector is found automatically when it is in the same folder (F16 is preferred, then BF16, then any).
4. The **Add a model** editor opens, pre-filled from **Settings** > **Model defaults**. The context length is capped at the length the model was trained for. The id is made from the model name and quant type.
5. Check the **Detected from the file** card (architecture, trained context, size, layers, quant, MoE experts, split parts, thinking template).
6. Change what you need and click **Save**, or **Save and load** to load it straight away.

Nothing is written to `models.ini` until you save. **Cancel** returns to **Models**.

### From Hugging Face

1. Go to **Hugging Face** (or **Models** > **Hugging Face**).
2. Type a search such as `qwen gguf` and press Enter. Change the order with the sort box: **Most downloaded**, **Most liked**, **Recently updated** or **Trending**. On first open the page searches `unsloth GGUF`.
   Every result shows its size in parameters, its trained context, whether it fits this PC, and coloured icons for
   what it can do (vision, audio, video, tools, reasoning, MoE, MTP, embeddings, reranking, code, gated). Hover an
   icon for its meaning; the legend under the search bar names them all. The fit pill reads:
   - **Fits GPU · 93K**: runs entirely in GPU memory at full speed, with up to that much context;
   - **GPU + RAM · 64K**: part of the model goes to system RAM; it works, but slower;
   - **Too large**: needs more memory than the GPUs and RAM together.
3. Click a result. The **Files** card shows links to the **Hugging Face page** and the base model, and the
   **Model card** card shows the repo's description (with the base model's card when the repo's own is short).
4. Pick a quant in **Quant**. Your **Preferred quant** is marked with ★ and selected first. The box under it says
   whether that quant fits, at what context, and how much memory it needs for weights and KV cache. The app reads
   the GGUF file's header from Hugging Face to make this exact. **All quants and how they fit this PC** lists
   every quant with its fit and size.
5. Choose the options:
   - **Projector (images and video)**: shown when the repo has `mmproj` files. F16 is selected by default; choose **None (text only)** to skip it.
   - **Model id (optional)**: leave it empty to use the repo name plus the quant.
   - **When finished** > **Add to the model list**: on by default.
6. Click **Download**. The button is disabled when the quant is larger than the free space on the download drive.
   When the quant is **Too large**, the app asks before downloading.

Progress appears under **Downloads**: bytes done, total, speed and time left. A download:

- needs the file size plus 1 GB free on the target drive, or it fails at once;
- resumes from `.part` files if it was interrupted, and retries network errors up to five times;
- continues by itself when the app starts again after being closed mid-download (**Settings → Hugging Face →
  Resume interrupted downloads**, on by default);
- can be stopped with its **Cancel** button;
- is saved under the **Download folder** in a sub-folder named after the repo.

When it finishes with **Add to the model list** on, the model is added to `models.ini` using your model defaults, and the card shows **Added to the models as '…'**. A **Download finished** or **Download failed** notification is sent.

Gated repos need a Hugging Face token (see section 11). Without one, the page shows **No Hugging Face token set**. If Hugging Face refuses a download, accept the repo's terms on huggingface.co and check the token.

### Editing, duplicating and removing

- **Edit** opens the full editor (see [PAGES.md](PAGES.md#model-editor)). If the model is loaded when you save, you are asked **Reload the model?**; choose **Reload now** to use the new settings. Renaming a loaded model unloads the old id.
- **Duplicate** saves a copy named `<id>-copy` (with **Load when the server starts** off) and opens it in the editor.
- **Remove** asks **Remove this model?**. The entry is removed from the list (and unloaded if it was loaded). The GGUF files stay on disk.
- **Options for all models** edits the `[*]` section of `models.ini`. Each model can override these values. After saving you are asked **Restart the server now?** because the router reads them at start.
- **Open models.ini** opens the file in its default editor. After editing it by hand, click **Reload list**.

---

## 4. Loading and unloading

A model can be loaded from several places, all of which call the router's load and unload endpoints:

- **Models**: **Load** or **Unload** on the model card.
- **Dashboard**: the load/unload button next to each model in the **Models** card.
- Tray menu: **Models** > model > **Load** / **Unload**.
- **Save and load** in the model editor.

Load buttons are disabled while the model server is not running. The **Models** page then shows **The model server is not running**; start it with **Start server** on the **Dashboard** or from the tray.

The router also loads and unloads by itself, depending on **Settings** > **Server**:

- **Load models on request**: when on, a request for a model that is not loaded loads it.
- **Models loaded at once**: loading one more unloads the least recently used.
- **Unload after idle (minutes)**: `0` means never.
- A model with **Load when the server starts** on (shown as **Loads at start**) loads when the server starts.

Status chips show **Loaded**, **Loading**, **Not loaded** or **Server off**. The app polls the router every 3 seconds and sends **Model loaded** / **Model unloaded** notifications on changes. If a load fails, a **Model failed** notification shows the router's message.

Only admin keys may load and unload models through the API.

---

## 5. API users and keys

Every client calls the gateway with a key. Send it as `Authorization: Bearer msk-…`, or in an `x-api-key` or `api-key` header.

### Creating a user

1. **API Users** > **New user**.
2. Fill in the form:
   - **Name** (required, unique) and **Description**.
   - **Kind**: **Person**, **Agent** or **Service**. Used for filtering and the avatar icon.
   - **Role**: **User**, or **Admin** (can also load and unload models and read server internals such as `/slots`, `/metrics` and `/props`).
   - **Expires**: a date, or empty for never. The key stops working at the end of that day.
   - **Requests per minute**, **Requests at the same time**, **Monthly token quota**: `0` = no limit.
   - **Color**, **Allowed models** (**All models**, or tick specific models), **Notes**.
3. Click **Save**. The **API key for …** dialog shows the new key once, with a **Copy** button and the warning **Copy it now**. Click **I saved the key** when done.

Generated keys are `msk-` followed by 40 random characters (about 240 bits). Monah Server stores only a hash of the key and a short preview (first 8 and last 4 characters).

### Custom keys

A custom key is a key you type yourself, for example one that existing clients already use. Use it only for that.

1. **API Users** > **Custom key**.
2. The **Add a custom key** dialog explains the risks (**Custom keys are less safe**): a custom key has full admin permissions, is reachable from the internet through the public endpoint, is usually weaker than a generated key, may be reused elsewhere, and cannot be shown again.
3. Tick **I understand the risks and want to add a full-permission custom key**. **Continue** stays disabled until you do.
4. In **Custom key details**, type or paste the key in **Key**. A meter shows its estimated strength (**About N bits · M characters**). The key must have at least 16 characters (leading and trailing spaces are removed) and must not belong to another user.
5. Fill in the rest of the form. **Role** is fixed to **Admin** (**Custom keys always have full permissions.**). Click **Save**.

Custom-key users carry a red **Custom key** chip. Replace the key with a generated one when you can (see below).

### Enabling, editing, rotating and deleting

Each user card has:

- an on/off switch: off makes the gateway answer HTTP 403 for that key;
- **Statistics**: opens the user's own usage page;
- **Edit**: the same form as above;
- **New key** (rotate): asks **Replace the key?**, then shows the new key once. The old key stops working at once. Rotating a custom-key user gives it a generated key;
- **Delete**: asks **Delete this user?**. Tick **Also delete this user's usage history** to remove its records from the usage database too.

### What the gateway enforces

| Situation | Response |
|---|---|
| Missing or unknown key | HTTP 401, and a **Rejected request** event |
| User disabled | HTTP 403 "This API key is disabled" |
| Key expired | HTTP 403 "This API key has expired" |
| Non-admin calls an admin endpoint | HTTP 403 |
| Model not in **Allowed models** | HTTP 403 |
| Over **Requests per minute** | HTTP 429 with `Retry-After: 20` |
| **Monthly token quota** used up | HTTP 429, and a **Token quota reached** event |
| Over **Requests at the same time** | HTTP 429 |

The page shows **No enabled admin** when there is no enabled admin user.

---

## 6. Usage statistics and export

**Usage** shows requests and tokens for all users. Click a row under **Per user**, or **Statistics** on a user card, to see one user. A user's page has a **Back** button to **API Users**.

Pick a period in the range box: **Last hour**, **Last 24 hours**, **Last 7 days** (default), **Last 30 days**, **Last 90 days** or **Last year**. The page shows:

- tiles: **Requests** (with a per-day rate), **Tokens** (prompt and completion), **Average time**, **Errors** (with the error rate), and **Active users** (or **Last used** with the last IP on a user's page);
- **Tokens over time** (**Prompt** / **Completion**) and **Requests over time** (**Successful** / **Errors**);
- **Tokens by model**, and **Tokens by user** (or **Requests by endpoint** for one user);
- **Per user** (all-users view only) and **Recent requests** (the latest 60; failed rows are highlighted and show the error as a tooltip).

The page does not update by itself. Click **Refresh** or change the range.

To export, click **Export CSV** or **Export JSON**. Every request in the selected range (for the shown user, or for everyone) is written to the file you choose, oldest first. CSV columns: `time, user_id, user, model, endpoint, method, status, prompt_tokens, completion_tokens, duration_ms, ttft_ms, stream, client_ip, user_agent, error`.

Old usage rows are removed at start-up according to **Keep usage history (days)** (Settings > **Data and backup**).

---

## 7. The playground

**Playground** is a chat that talks to the router directly on this PC. It needs no API key, and its requests are not counted as user usage.

1. Pick a **Model**. The default is the model you came from (**Try in the playground** on a model card), else the first loaded model, else the first model in the list.
2. Optionally set **Reasoning effort** (**Model default**, off, low, high, xhigh), **Max output tokens** (default 4096) and a **System prompt**.
3. Type a message and click **Send** or press **Ctrl+Enter**.
4. To add images, click **Attach an image** (PNG, JPG, WebP, GIF, BMP). Attachments appear as chips; click one to remove it. Images need a model with a projector.

The answer streams in. If the model thinks, a **Thinking** panel shows the reasoning text. While it streams, the line under the input shows an estimate of tokens per second. When it ends, it shows llama.cpp's timings (prompt and answer tokens and speeds), the time to the first token and the total time.

**Stop** cancels the answer and keeps what has arrived, marked `[stopped]`. **New chat** clears the conversation. The server must be running; otherwise a **The model server is not running** toast appears.

---

## 8. Configuring agents

**Agents** writes Monah Server into coding agents' configuration files. Each agent gets its own API user of kind **Agent**, so its usage shows separately.

1. Under **Models to offer**, tick the models the agent should see (all are ticked). Context sizes come from each model's settings, divided by its concurrent slots unless the KV cache is unified.
2. Under **Endpoint**, set **Use the public URL**. On: the public URL, for agents on other machines. Off: `http://127.0.0.1:<port>/v1`.
3. On an agent card, click **Configure** (or **Create config** if the agent was not found). Confirm the **Configure …?** dialog.

Configuring creates the agent's API user, or gives an existing one a new key, and backs up the config file to `agents\backups` first. The result line under the buttons says where the file was saved and what to do next. **Open config** opens the file (or its folder). **Config backups** at the top opens the backup folder.

| Agent | What is written |
|---|---|
| **opencode** | A provider in `~/.config/opencode/opencode.json(c)` with every selected model, its context, image input and reasoning-effort variants. |
| **Codex CLI** | A managed block in `~/.codex/config.toml`: a `monah` provider (Responses API) and a `monah` profile per model. The key goes in the user environment variable `MONAH_CODEX_API_KEY`. Run `codex --profile monah` in a new terminal. If the file already has a `[model_providers.monah]` section outside the managed block, remove it first. |
| **pi** | A provider in `~/.pi/agent/models.json` with pi's thinking levels mapped to the model's efforts. |
| **Claude Code** | `agents\claude-monah.cmd`, which runs `claude` against Monah Server. The folder is added to your user PATH. Open a new terminal and run `claude-monah`. Your normal `claude` command is unchanged. |
| **Continue** | A managed block of models in `~/.continue/config.yaml`. Reload Continue to see them. |

**Cursor**, **Antigravity** and **Any OpenAI client** are manual. Their cards show the **Base URL** and **Model id** with copy buttons, and a **Create a key for …** button that creates (or re-keys) the agent's API user and shows the key once. Cursor always gets the public URL, because it calls models from its cloud. **Any OpenAI client** also shows PowerShell and bash environment variables and a `curl` test, with `<your key>` where the key goes.

---

## 9. Integrations, workflows and speech

Images, image edits, 3D and speech use the same gateway and API keys as the language models:

- `POST /v1/images/generations`, `POST /v1/images/edits`, `POST /v1/3d/generations`;
- `POST /v1/audio/transcriptions`, `/v1/audio/translations`, `POST /v1/audio/speech`, `GET /v1/audio/voices`.

Every served workflow and installed speech model appears on `/v1/models`. See [API.md](API.md) for the fields.

### ComfyUI (images, edits, 3D)

With **Find ComfyUI automatically** on, Monah Server finds ComfyUI Desktop on this PC, connects to it and, with
**Start ComfyUI when needed**, starts it on the first request. The **Image generation** card shows the connection.

1. Open **Workflows** (or one of its types in the menu). The **ComfyUI template library** lists ComfyUI's templates;
   turn on **Hide paid API templates** to see only local ones.
2. Click **Serve on the API** on a template. It becomes a model id, e.g. `z-image-turbo`. Edit **Model id** if you
   want another name.
3. If files are missing, click **Download models**, or just send a request: with **Download missing models** on, the
   files download into ComfyUI's model folders first. Progress shows on the **Hugging Face** page.
4. Click **Test** to try it in the app.

Set the **Default image model**, **Default image edit model** and **Default 3D model** in **Integrations**: they answer
requests that send OpenAI names such as `dall-e-3` or `gpt-image-1`. Your own workflow files can be added with
**Add workflow file**.

### Local speech

1. In **Integrations → Speech models**, download a model from the **Catalog**: for example *Whisper* or *Parakeet*
   for speech to text and *Kokoro* or *Kitten* for text to speech. **Search Hugging Face** finds more sherpa-onnx
   models; the Hugging Face page lists them too under *Speech to text* / *Text to speech*.
2. Set **Provider** to **Local models (this PC)** on the **Speech to text** and **Text to speech** cards and pick the
   **Default model** and **Voice**.
3. Use **Try it** to transcribe a file or hear a voice.

Speech runs on the CPU. MP3, Opus, AAC and FLAC need ffmpeg, which the installer adds (**Help → Updates** otherwise).
English voices spell out numbers and acronyms. Whisper transcribes Hebrew; there is no open Hebrew voice in this
runtime yet.

### Memory

The **Resources** page shows VRAM per GPU and every model and workflow. With the **Smart** policy, requests that need
memory unload idle models (least recently used first) and free ComfyUI's cache, and models unloaded for a ComfyUI job
are loaded again afterwards. **Pin** keeps a model loaded. **One at a time** keeps a single heavy workload in VRAM;
**Manual** never unloads anything by itself.

---

## 10. Logs

**Logs** shows what the app, the gateway and `llama-server` write, live.

- Filter with **Search the log**, the level box (**All levels**, **Info and above** (default), **Warnings and errors**, **Errors only**) and the source box (**All sources**, llama-server, **Gateway**, **Model server**, app).
- **Follow** keeps the view scrolled to the newest line. The line count is shown next to it.
- **Copy** copies the filtered lines. **Export** saves them to a `.log` file.
- **Clear view** empties the in-memory log buffer. The log files are not touched.
- **Log folder** opens `logs\`. Files older than **Keep log files (days)** are deleted at start-up.

---

## 11. Settings

**Settings** has one tab per section. Changes are saved to `config\monah.json` as you make them. Text boxes save when you leave them. Some changes need the gateway and server to restart: a **Restart needed** banner then appears with **Apply and restart**. At the top are **Open config file** and **Data folder**.

### General

**Start with Windows** (starts in the tray when you sign in), **Start hidden in the tray** (when started by Windows), **Start the server with the app**, **Restart after a crash**. Under **Window**: **Close button hides to the tray**, **Ask before exiting**, **Your name**.

### Appearance

See section 13.

### Personalization and interface size

**Interface size** scales the whole window (text, cards, charts and controls) from 60 % to 150 %. Pages still reflow to the space they have, and the window's own caption buttons keep their normal size.

- Drag the slider (5 % steps), or click a preset: **Compact · 80%**, **Default · 90%**, **Comfortable · 100%**, **Large · 115%**.
- Keyboard: **Ctrl + plus** and **Ctrl + minus** (main keyboard or numpad) change it by 5 %; **Ctrl + 0** resets it to 90 %. A toast shows the new size.

Under **Layout**:

- **Content width**: **Full window**, 1200, 1400, 1600 (default) or 1920 px.
- **Chart height (px)**: height of the dashboard's live charts, 80 to 400. Applies the next time the dashboard opens.

Under **Dashboard sections**, switch sections of the dashboard off or on: **Server status**, **Endpoints**, **Stat tiles**, **Live hardware gauges**, **Live charts**, and **GPUs, models, latest requests and disks**. Changes apply the next time you open the dashboard.

### Network and security

- **Gateway**: **Listen on** (**All addresses (0.0.0.0)** or **This PC only (127.0.0.1)**), **Public port**, **Public URL**, **Allowed web origins (CORS)**.
- **Security**: **Require an API key**. Turning it off asks **Allow requests without a key?** first; only do this on a trusted private network. Also **Trust X-Forwarded-For**, **Serve llama.cpp's web UI**, **Firewall: local network only**, and **Windows firewall rule** with **Create or update rule** (asks for admin rights).
- **Limits**: **Max request size (MB)**, **Request timeout (minutes)**.
- **Compatibility**: **Reasoning-effort aliases**, one `value = replacement` per line (by default `medium = high`, `minimal = low`, `max = xhigh`).

### Server, Hardware, Model defaults

- **Server**: path to `llama-server.exe`, the `models.ini` path, **Internal port**, **Extra arguments**; under **Model router**: **Models loaded at once**, **Unload after idle (minutes)**, **Load models on request**, **Memory margin (MiB)**, **Prometheus metrics**, **llama-server log detail**, **Crash restarts per 10 minutes**. The section also shows the **Current llama-server command** and process id.
- **Automatic GPU placement** in **Hardware** is on by default. Restart the server after changing it. Leave **Devices** and **Tensor split** blank to let Monah choose. To pin a model, set its **Devices** in the model editor.
  - Monah reads free memory from the installed llama.cpp backend. It estimates the space for GGUF weights, projector, context cache and working buffers. When one GPU fits, it prefers the card with the most usable memory. Larger models can split by layer across GPUs on the same backend. The memory estimate is approximate. A longer context can change the selection.
  - Monah checks at startup, when reloading the model list and before an explicit cold load. Check **Logs** for placement decisions. Running models stay where they are. CPU-only systems, single GPUs, missing information, insufficient aggregate GPU memory, extra server arguments and manual placement use llama.cpp's own settings. Your saved presets stay intact.
  - For a new auto-detected local NVIDIA ComfyUI Desktop session, Monah requests the least busy suitable GPU using the workflow memory estimate and reserve under **Resources**. It uses the configured job estimate until it learns a peak. The choice lasts for that Desktop process. Existing sessions, explicit device settings and remote endpoints keep their assignments. This does not start a second queue.
- **Hardware**: GPUs and CPU found, and **Devices**, **Free VRAM per GPU (MiB)**, **Tensor split**, **CPU threads** (written to the `[*]` section of `models.ini`); alert thresholds **GPU temperature alert (°C)** and **VRAM alert (%)**; **Sample every (ms)** and **Chart history (minutes)**.
- **Model defaults**: the values used when a model is added: context, concurrent requests, cache types, sampling (with **Use Qwen thinking values** and **Use Qwen instruct values** shortcuts) and media options.

### Notifications

**In-app toasts**, **Windows notifications**, **Notification sound**, **Toast duration (seconds)**, the test buttons **Show a test toast** and **Show a Windows notification**, and the per-event list under **Events** (see section 2).

### Hugging Face

Paste a token in **Access token** and click **Save**: it is stored encrypted, and the app checks it with Hugging Face (**Signed in to Hugging Face as …** or **The token was refused**). **Remove token** deletes it. Also **Download folder**, **Preferred quant** (default `Q4_K_M`) and **Resume interrupted downloads**.

### About

Version, runtime, data folder, and the **Documentation** and **llama.cpp** buttons.

---

## 12. Backup and restore

In **Settings** > **Data and backup**:

### Retention

**Keep log files (days)** and **Keep usage history (days)**. The size of the usage database is shown below. **Clean up now** applies both limits at once. **Delete all usage** asks **Delete all usage history?** and deletes every usage record; users and models are kept.

### Backup and restore

1. Tick what to include: **Settings**, **API users** and **Model list** (on by default), **Usage history** and **Log files** (off by default).
2. Click **Create backup** and choose where to save the `.monahbackup` file.

Secrets in the backup stay encrypted for the Windows account that made it. On another account or PC, enter them again (Hugging Face token, integration keys). API keys are hashes, so they keep working after a restore.

To restore, click **Restore backup**, pick a `.monahbackup` (or `.zip`) file and confirm **Restore this backup?**. Monah Server first saves the current state to `backups\before-restore-….monahbackup`. It then restores the settings, users, model list and usage history found in the file (log files are not restored), reloads the model list, language and theme, and restarts the gateway and server.

**Export settings as JSON** saves `monah.json` alone to a file of your choice.

### Reset

**Reset settings** asks **Reset all settings?**, saves a backup to `backups\before-reset-….monahbackup`, and puts every setting back to its default. The `models.ini` path, API users, models and usage history are kept. Click **Apply and restart** in the banner afterwards.

---

## 13. Switching language and theme

### Language

Use the language button in the title bar, or **Settings** > **Appearance** > **Language**. English and Hebrew (עברית) are available. The change applies at once: the menu is rebuilt and the current page reloads. Hebrew switches the whole layout to right-to-left; the log view stays left-to-right.

### Theme

Use the theme button in the title bar, or **Settings** > **Appearance** > **Theme**, which shows each theme as a card with its colours. There are 20 themes: **System**, **Dark**, **Light**, Arc Dark, Solarized Dark, Solarized Light, Deep Space, Dracula, Nord, Monokai, One Dark, Tokyo Night, Catppuccin Mocha, Catppuccin Latte, Rosé Pine, GitHub Dark, GitHub Light, Gruvbox, Synthwave '84 and Midnight OLED.

Under **Look**:

- **Accent color**: **Theme accent**, or Indigo, Blue, Cyan, Emerald, Amber, Red, Pink or Violet.
- **Mica background**: the translucent Windows 11 material. It applies to the **System**, **Light** and **Dark** themes only.

---

## 14. Updates

**Help & About → Updates** lists Monah Server, llama.cpp, ffmpeg, the NVIDIA driver, ComfyUI Desktop and the speech
runtime with their installed and newest versions.

- Monah Server checks at startup and every **Check every (hours)**, and in between looks for a new release every
  **Watch for new releases every (minutes)** (5 by default; 0 turns it off). With **Install app updates
  automatically**, a new version installs within minutes of being published: it is downloaded, checked against their SHA-256 and installed while the app is idle;
  the app restarts by itself. If requests are running, it waits until they finish (**Only when idle**) and tries
  again at the next watch. While an app update installs, the window is blurred and a card with the 72Nation
  logo shows the stage, a live progress bar, the size and the speed. If the download is interrupted, it resumes
  where it stopped; if the app closes mid-update, it finishes the update at the next start.
- **Update llama.cpp automatically** installs the newest official build for your GPU (**llama.cpp build**:
  Automatic picks CUDA 13 or 12 by driver, Vulkan for AMD and Intel, CPU otherwise). The server restarts on the new
  build; if it does not start, the previous one is restored.
- **Skip this version** hides an update until a newer one comes out.

## 15. Installing on another PC

<!-- release:start -->
**Latest release: [v1.2.0](https://github.com/72nation/monah-server/releases/tag/v1.2.0)** (2026-12-21) · [MonahServer-1.2.0-Setup.exe](https://github.com/72nation/monah-server/releases/download/v1.2.0/MonahServer-1.2.0-Setup.exe) · `winget install 72Nation.MonahServer` · [changelog](https://github.com/72nation/monah-server/blob/main/docs/CHANGELOG.md)
<!-- release:end -->

Run `MonahServer-<version>-Setup.exe`. Setup:

1. detects the GPUs and driver and shows what it will install;
2. downloads the matching llama.cpp build and CUDA runtime, ffmpeg and the Visual C++ runtime;
3. optionally installs ComfyUI Desktop and starts Monah Server with Windows;
4. opens the NVIDIA driver page when the driver is missing or too old.

Data stays in `%USERPROFILE%\MonahServer`; uninstalling keeps it.

## 16. Help and support

**Help & About** shows the version, credits (Andre Ross · 72Nation LLC), links to 72nation.com, GitHub and Hugging
Face, the installed guides and **Email support**, which writes to ross@72nation.com with your versions and hardware
filled in.
