<div align="center">

<img src="src/MonahServer/Assets/monah-256.png" width="96" alt="Monah Server icon">

# Monah Server

**The local AI server for llama.cpp, with a real Windows app around it.**

Run GGUF models on your own GPUs behind an OpenAI-compatible API with keys, quotas and usage analytics.
Add local speech, images and 3D, and connect your coding agents in one click. Every option is configurable.

[![Latest release](https://img.shields.io/github/v/release/72nation/monah-server?label=download&color=7c5cff)](https://github.com/72nation/monah-server/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/72nation/monah-server/total?color=22c55e)](https://github.com/72nation/monah-server/releases)
[![Release](https://github.com/72nation/monah-server/actions/workflows/release.yml/badge.svg)](https://github.com/72nation/monah-server/actions/workflows/release.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![Windows 10/11 x64](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078d4)

[**Download for Windows**](https://github.com/72nation/monah-server/releases/latest) ·
[Wiki](https://github.com/72nation/monah-server/wiki) ·
[API](docs/API.md) ·
[User guide](docs/USER-GUIDE.md)

<!-- release:start -->
**Latest release: [v1.1.0](https://github.com/72nation/monah-server/releases/tag/v1.1.0)** (2026-12-05) · [MonahServer-1.1.0-Setup.exe](https://github.com/72nation/monah-server/releases/download/v1.1.0/MonahServer-1.1.0-Setup.exe) · `winget install 72Nation.MonahServer` · [changelog](https://github.com/72nation/monah-server/blob/main/docs/CHANGELOG.md)
<!-- release:end -->

<img src="docs/images/dashboard.png" alt="Monah Server dashboard: server status, endpoints, live CPU, RAM and GPU gauges and charts" width="900">

</div>

## Why Monah Server

llama.cpp is the fastest way to run open models locally, but `llama-server` is a command line with a few hundred
flags. Monah Server turns it into a server you can manage, share and trust:

- **One installer, no setup.** It detects your GPU and driver, then installs the matching llama.cpp build (CUDA 13,
  CUDA 12, Vulkan or CPU), the CUDA runtime, ffmpeg and the Visual C++ runtime.
- **Every llama.cpp option has a UI.** Context, KV cache types, GPU split, flash attention, speculative decoding,
  sampling defaults, projectors and more, per model, written to a standard `models.ini`.
- **An API you can hand out.** It speaks OpenAI (`/v1/chat/completions`, `/v1/responses`, embeddings, images, audio)
  and Anthropic (`/v1/messages`), with per-person keys, rate limits, monthly token quotas and allowed-model lists.
- **It manages your VRAM for you.** The resource manager loads models on demand and unloads idle ones. When an image
  or 3D job needs the GPU, it makes room, runs the job and reloads your language model afterwards.
- **It stays current.** The app, llama.cpp and ffmpeg update themselves. Updates are checked against their SHA-256,
  and a llama.cpp build that fails to start is rolled back automatically.

## Features

| | |
|---|---|
| **Models** | Chat, vision and omni GGUFs through llama.cpp's router: load on demand, unload when idle, several at once. Embedding and reranker models (Jina, BGE, Qwen3-Embedding, nomic, …) are detected and served on `/v1/embeddings` and `/v1/rerank`. |
| **Hugging Face** | Search the Hub, see only models this stack can run, pick a quant and projector, and download with resume. The model is added automatically. |
| **Speech** | Local speech to text (Whisper, NVIDIA Parakeet, SenseVoice, Moonshine) and text to speech (Kokoro, Kitten, Piper, MMS) inside the app, with no Python. OpenAI-compatible `/v1/audio/*`. |
| **Images and 3D** | ComfyUI Desktop is detected and started when needed. Any template or workflow becomes an API model on `/v1/images/generations`, `/v1/images/edits` or `/v1/3d/generations`. Missing model files are downloaded for you. |
| **API users** | Hashed keys, roles, rate and concurrency limits, monthly token quotas and allowed-model lists. |
| **Usage** | Every request is logged with user, model, endpoint, tokens, duration and status. Charts, per-user pages, and CSV/JSON export. |
| **Live monitoring** | CPU, RAM and each GPU (load, VRAM, temperature, power), requests and tokens per second, updated every second. |
| **Coding agents** | One-click setup for opencode, Codex CLI, pi, Claude Code and Continue, plus instructions for Cursor, Antigravity and any OpenAI client. Each agent gets its own key, so its usage shows separately. |
| **Windows app** | 20 themes, English and Hebrew (RTL), adjustable interface size, fully responsive. Tray icon, notifications, start with Windows, and backup and restore. |

<table>
<tr>
<td><img src="docs/images/resources.png" alt="Resources page: VRAM per GPU and the memory policy"></td>
<td><img src="docs/images/hugging-face.png" alt="Hugging Face page: search, results and downloads"></td>
</tr>
<tr>
<td align="center"><b>Resources:</b> VRAM per GPU and the memory policy</td>
<td align="center"><b>Hugging Face:</b> search and download models</td>
</tr>
<tr>
<td colspan="2"><img src="docs/images/integrations.png" alt="Integrations page: ComfyUI and local speech"></td>
</tr>
<tr>
<td colspan="2" align="center"><b>Integrations:</b> ComfyUI images and 3D, and local speech behind the same keys</td>
</tr>
</table>

## Get started

1. **Download** [the latest `MonahServer-<version>-Setup.exe`](https://github.com/72nation/monah-server/releases/latest)
   and run it, or use `winget install 72Nation.MonahServer`. You need Windows 10 (19041+) or 11, x64. An NVIDIA GPU with a recent driver gets CUDA; AMD and Intel
   GPUs get Vulkan; anything else runs on the CPU.
2. **Add a model:** **Hugging Face** → search (for example `qwen gguf`) → pick a quant → **Download**.
3. **Create a key:** **API Users** → **New user**. The key is shown once.
4. **Call it** from anything that speaks OpenAI:

```bash
curl http://127.0.0.1:8504/v1/chat/completions \
  -H "Authorization: Bearer $MONAH_KEY" -H "Content-Type: application/json" \
  -d '{"model":"<your model id>","messages":[{"role":"user","content":"Hello!"}]}'
```

```python
from openai import OpenAI
client = OpenAI(base_url="http://127.0.0.1:8504/v1", api_key=MONAH_KEY)
print(client.chat.completions.create(model="<your model id>", messages=[{"role": "user", "content": "Hello!"}]).choices[0].message.content)
```

Speech, images and 3D use the same key: `/v1/audio/speech`, `/v1/audio/transcriptions`, `/v1/images/generations`
and `/v1/3d/generations`. See the [API reference](docs/API.md).

## Documentation

All docs are also in the [wiki](https://github.com/72nation/monah-server/wiki).

| Document | For |
|---|---|
| [User guide](docs/USER-GUIDE.md) | Using the app, task by task. |
| [App pages](docs/PAGES.md) | Every page: widgets, actions and responsive behaviour. |
| [API](docs/API.md) | The gateway: authentication, endpoints, limits, errors and usage logging. |
| [Configuration](docs/CONFIG.md) | Every setting in `config\monah.json` (generated). |
| [Security](docs/SECURITY.md) | Keys, secrets, network exposure and a checklist before going online. |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | Known problems and fixes. |
| [Privacy policy](docs/PRIVACY.md) | What stays on your PC and when the app goes online (no telemetry). |
| [Architecture](docs/ARCHITECTURE.md) | How the parts fit together: startup, threads and data files. |
| [Development](docs/DEVELOPMENT.md) | Build, deploy, test, localize and release. |
| [Code reference](docs/CODE-REFERENCE.md) | Every file, type and member (generated). |
| [Changelog](docs/CHANGELOG.md) | Version history. |
| [AGENTS.md](AGENTS.md) | Rules and map for coding agents working on this repo. |

## Build from source

You need Windows 10/11 x64 and the .NET 10 SDK. Python 3 and Inno Setup 6 are needed only for the installer.

```powershell
git clone https://github.com/72nation/monah-server.git
cd monah-server
powershell -File tools\setup-dev.ps1   # git hooks: Conventional Commits and a version check
powershell -File tools\deploy.ps1      # build, install to %USERPROFILE%\MonahServer\app and start
powershell -File tools\release.ps1     # build the installer into release\
```

## Versions and releases

Versions are `MAJOR.FEATURES.FIXES`. They are decided automatically from
[Conventional Commits](https://www.conventionalcommits.org) on every push to `main`:

| Commit | Example | Version |
|---|---|---|
| `fix:` / `perf:` / `security:` | `fix(gateway): keep usage on cancelled streams` | 1.4.2 → **1.4.3** |
| `feat:` | `feat: video input in the playground` | 1.4.2 → **1.5.0** |
| `feat!:` or a `BREAKING CHANGE:` footer | `feat!: new config format` | 1.4.2 → **2.0.0** |
| `docs:` `chore:` `ci:` `refactor:` `test:` … | `docs: API examples` | no release |

The [Release workflow](.github/workflows/release.yml) then builds the installer, tests it on clean Windows Server 2022
and 2025 machines (silent install, dependency downloads, gateway check, uninstall), and only then tags the version and
publishes the release. Installed apps update themselves from it.

## Contributing

Issues and pull requests are welcome. Read [AGENTS.md](AGENTS.md) for the rules (localized strings, responsive
layouts, every option configurable) and use Conventional Commit messages.

## Credits and license

Monah Server is developed by **Andre Ross** at **[72Nation LLC](https://72nation.com)**.
[GitHub](https://github.com/72nation) · [Andre Ross](https://github.com/ross-sec) · [Hugging Face](https://huggingface.co/ross-dev) ·
Support: [ross@72nation.com](mailto:ross@72nation.com)

Released under the [MIT License](LICENSE). It builds on [llama.cpp](https://github.com/ggml-org/llama.cpp) (MIT),
[sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0), ONNX Runtime, the Windows App SDK and .NET (MIT).
ComfyUI and FFmpeg are separate programs under their own licenses. Models keep their own licenses.
