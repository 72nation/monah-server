# Troubleshooting

Logs are in `%USERPROFILE%\MonahServer\logs` (`monah-YYYYMMDD.log`, plus `crash.log` when the app could not start).
The **Logs** page shows the same with filters. For help, use **Help & About → Email support**: it opens a message to
ross@72nation.com with your versions and hardware (never keys).

## Server and models

| Symptom | Cause and fix |
|---|---|
| Status pill says **Error** right after start | `llama-server.exe` is missing or does not run. **Help → Updates** shows llama.cpp as *Missing*: click **Install**. On NVIDIA, check that the driver is 580 or newer for CUDA 13 builds (older drivers get the CUDA 12.4 build automatically). |
| The server stops at start with **The path cannot be traversed because it contains an untrusted mount point** (often right after an update) | Windows RedirectionGuard was passed on to the app by the program that started it (1.1.0's installer started the app directly after an update). With the guard on, llama-server cannot follow the symbolic links of the Hugging Face cache in `~/.cache/huggingface`. Since 1.1.1 the installer starts the app through Explorer, the app restarts itself without the guard if it gets it anyway, and llama-server uses its own cache folder (`data\hf-cache`). On 1.1.0, close Monah Server from the tray and start it from the Start menu. |
| Requests run one after another instead of at the same time | The model has one slot. In the model editor set **Concurrent requests (slots)** above 1 and turn on **Unified KV cache**, so every request can still use the full context. New models get both from **Settings → Model defaults → Concurrent requests**. |
| A model fails to load (out of memory) | Lower its context in the model editor, or let the resource manager make room (Resources → policy **Smart**). Pinned models are never unloaded. |
| Requests get **503 server_busy** | The resource manager could not free enough VRAM in `resources.queueTimeoutSeconds`: a pinned model or a long ComfyUI job holds it. See **Resources → Decisions**. |
| After a llama.cpp update the server does not start | The updater restores the previous build automatically. The failed build is kept as `llama.cpp.failed-<tag>`. Turn off **Update llama.cpp automatically** to stay on a version. |
| `/v1/embeddings` or `/v1/rerank` says the model does not support it | The model was added before 1.0.0 or by hand. In the model editor, set **embeddings** (or **reranking** and **pooling = rank**). |

## Hugging Face downloads

| Symptom | Cause and fix |
|---|---|
| Downloads are extremely slow (KB/s) | Windows proxy auto-detection (WPAD) slows .NET downloads on some networks. Keep **Settings → Network → Use the Windows proxy for downloads** off unless your network requires a proxy. |
| "gated or private" | Accept the model's terms on huggingface.co and set your token in **Settings → Hugging Face**. |
| A download stops | A connection that delivers nothing for 45 s is dropped and resumed automatically, up to 8 times. Partial files (`.part`) resume where they stopped. |

## ComfyUI (images, edits, 3D)

| Symptom | Cause and fix |
|---|---|
| "ComfyUI was not found" | Install ComfyUI Desktop (comfy.org/download, or the installer option), or set its URL in **Integrations**. |
| **503** "still downloading" on the first image | The workflow's models are downloading into ComfyUI's model folders. Progress is on the **Hugging Face** page and in **Workflows**. Retry when done. |
| **424** model not ready | Automatic model download is off. Use **Workflows → Download models**, or turn the option on in **Integrations**. |
| A template fails with missing nodes | The template needs custom nodes. Install them in ComfyUI (Manager), then retry. |
| Generation is slow the first time | Models are loaded into VRAM. Large language models are unloaded for the job and reloaded afterwards (**Resources → Reload models after a job**). |

## Speech

| Symptom | Cause and fix |
|---|---|
| "ffmpeg was not found" | Only WAV input and WAV/PCM output work without ffmpeg. Install it from **Help → Updates**. |
| A voice produces no audio | The text is not in the voice's language. English Kitten, Piper and Kokoro voices use the shared English lexicon, downloaded on first use. Check the log if it could not be downloaded. |
| Some words are skipped | Words missing from the English lexicon (names, rare words) are skipped. Numbers and acronyms are spelled out automatically. |
| Hebrew speech output | No open Hebrew TTS model runs in sherpa-onnx yet. Hebrew transcription works with Whisper models (small or larger recommended). |

## Window and UI

| Symptom | Cause and fix |
|---|---|
| Everything is too small or too large | **Ctrl + / Ctrl −** or **Settings → Appearance → Interface size**. The caption buttons scale with it. |
| The app keeps running after closing the window | **General → Close to tray** is on. Use the tray menu **Exit**. |
| Agents show "not found" | Detection looks for the agent's command on PATH (`opencode`, `codex`, `pi`, `claude`, `cursor`, `antigravity`) and its config folder. Install it, or use **Configure anyway**. |

## Installer

| Symptom | Cause and fix |
|---|---|
| A component could not be downloaded | Setup continues without it. Install it later from **Help → Updates**. The setup log is `%TEMP%\monah-setup.log`. |
| NVIDIA GPU but no driver | Setup offers the NVIDIA driver page. Until a driver is installed, the Vulkan build of llama.cpp is used. |
