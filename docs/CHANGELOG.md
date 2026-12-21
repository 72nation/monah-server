# Changelog

Monah Server follows [semantic versioning](https://semver.org). The version is set once, in
`src/MonahServer/MonahServer.csproj` (`<Version>`); the app, the installer and the update check read it from there.

## 1.2.0 (2026-12-21)

### Features
- Place models and local ComfyUI sessions on available GPUs ([01dac0c](https://github.com/72nation/monah-server/commit/01dac0c6c17359e761b7d0d9ba926123eec0a3eb))

## Unreleased

- Monah can choose GPUs for local models and new NVIDIA ComfyUI Desktop sessions. Settings → Hardware controls automatic placement.

## 1.1.2 (2026-12-05)

### Fixes
- Title bar updates indicator with live progress, Update and Skip ([1d1d1c1](https://github.com/72nation/monah-server/commit/1d1d1c14d5d856b2a8dfe3c979bc0da86471a14a))

## 1.1.1 (2026-12-05)

### Fixes
- Start llama-server after updates; install new releases within minutes; unified slots ([15bcb5f](https://github.com/72nation/monah-server/commit/15bcb5f0af4bef48d0c13ee33c5d72ae8688dab3))

## 1.1.0 (2026-12-05)

### Features
- Model cards, fit check and capability icons; live downloads and update screen ([3dfbdef](https://github.com/72nation/monah-server/commit/3dfbdef2aec370760fa1002babebe2f7a08a6534))

## 1.0.1 (2026-12-04)

### Fixes
- Wake sleeping models on request instead of waiting for them to load ([c7af74c](https://github.com/72nation/monah-server/commit/c7af74c3d4ef6f0e804938dbef68cf4e50b567d8))

## 1.0.0 (2026-12-04)

First public release, by Andre Ross · 72Nation LLC.

### Models and runtimes
- **llama.cpp router** for chat, vision and omni GGUF models, with every llama-server option editable per model.
- **Embedding and reranker GGUFs** (Jina, BGE, Qwen3-Embedding/Reranker, nomic, …) are detected when downloaded and
  served on `/v1/embeddings` and `/v1/rerank` with the right flags (`embeddings`, `reranking`, `pooling = rank`).
- **Local speech** with sherpa-onnx inside the app, no extra service:
  - speech to text: Whisper (tiny to large-v3, turbo), NVIDIA Parakeet TDT v2/v3, SenseVoice, Moonshine;
  - text to speech: Kokoro, Kitten, Piper and Meta MMS voices.
- **ComfyUI integration:**
  - ComfyUI Desktop is detected, connected and started on demand;
  - any template or workflow file can be served as a model, by type: image, edit, 3D, video, audio;
  - missing model files are downloaded into ComfyUI's model folders automatically.
- **Hugging Face search** lists only models this stack can run, filtered by type (chat, vision, omni, embedding,
  reranker, speech to text, text to speech).

### API
- New endpoints:
  - `/v1/images/generations`, `/v1/images/edits` and `/v1/3d/generations`;
  - `/v1/audio/transcriptions`, `/v1/audio/translations`, `/v1/audio/speech` and `/v1/audio/voices`;
  - `/v1/generated/{name}`, for files returned with `response_format: "url"`.
- `/v1/models` lists models from all runtimes. Each entry has a `monah.kind`, `runtime` and `endpoint`.
- OpenAI model names (`whisper-1`, `tts-1`, `dall-e-3`, `gpt-image-1`, …) map to the default local model.

### Memory management
- A **resource manager** shares VRAM between llama.cpp, ComfyUI and speech:
  - it learns each model's real footprint;
  - when memory is short it unloads idle models (least recently used first) and frees ComfyUI's cache;
  - it serializes generation jobs and reloads models afterwards;
  - pinned models are never unloaded.
- Three policies: smart, one at a time, and manual. The **Resources** page shows live VRAM per GPU, every workload and
  the decision log.

### App
- New pages:
  - **Workflows**, with sub-items per type in the menu;
  - **Resources**;
  - **Help & About**: credits, links, support email, updates, system info, docs and licenses.
- Integrations page rebuilt:
  - ComfyUI connection;
  - speech providers;
  - a speech model manager (catalog, Hugging Face search, any repo);
  - "Try it" tests for transcription and speech.
- **Caption buttons** (minimize, maximize, close) are drawn by the app and scale with the interface size.
- **Agents:**
  - agents are detected by their executables on PATH, not only by config folders;
  - "Open config" opens the file in an editor (it used to run Claude Code's `.cmd` launcher);
  - Claude Code also offers its `settings.json`.
- Tray **Exit** asks for confirmation like the window does (`general.confirmExit`).
- Downloads connect directly by default (`network.useSystemProxy`), and a stalled connection is resumed after 45 s.

### Updates and installer
- **Installer** (Inno Setup, English and Hebrew, 72Nation branding):
  - detects GPUs and the NVIDIA driver;
  - downloads the matching llama.cpp build (CUDA 13.5, CUDA 12.4, Vulkan or CPU), the CUDA runtime, ffmpeg and the
    Visual C++ runtime, with progress;
  - can install ComfyUI Desktop.
- The app installs missing components (llama.cpp, ffmpeg) itself, not only updates them.
- **winget:** `winget install 72Nation.MonahServer`.
- **Auto-updates** (Help → Updates):
  - app releases from GitHub, with SHA-256 check and silent install;
  - llama.cpp builds, with a backup and automatic rollback if the new build does not start;
  - ffmpeg, for the managed copy;
  - updates install only while idle.
- Config upgrades from earlier builds automatically (config version 3).
- On first start the app creates an empty model list, so the server runs before any model is added.

### Project
- Open source under the MIT License, with the docs also published as a GitHub wiki.
- Automatic releases: Conventional Commits decide the next `MAJOR.FEATURES.FIXES` version. Every release is built
  and its installer tested on clean Windows Server 2022 and 2025 machines before it is published.
