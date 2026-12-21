# Gateway API

Monah Server exposes llama.cpp's OpenAI-compatible API through its own gateway, which adds API keys, limits and
usage accounting. Any OpenAI-compatible client works: set the base URL and the API key.

Automatic GPU placement is a server setting. Clients continue to use the same model IDs, authentication and request fields. No device argument is required.

| | Default |
|---|---|
| Local | `http://127.0.0.1:8504/v1` |
| LAN | `http://<pc-ip>:8504/v1` |
| Internet | `network.publicUrl` (e.g. `https://llm.example.com/v1`, through a reverse proxy) |
| Model id | the section name in `models.ini`, e.g. `monah` |

## Authentication

Send the key in any of these headers:

```
Authorization: Bearer msk-…
x-api-key: msk-…          (Anthropic-style clients)
api-key: msk-…            (Azure-style clients)
```

Keys are created in **API Users**: generated keys start with `msk-` and carry 240 random bits. A custom key is any
string of 16 or more characters, with admin rights. Only a SHA-256 hash is stored.

| Status | When |
|---|---|
| 401 `authentication_error` | No key, or an unknown key. |
| 403 `permission_error` | The user is disabled or expired, the key may not use the requested model, or the endpoint is admin-only. |
| 429 `rate_limit_error` | The per-minute limit (`Retry-After` header set), the concurrent-request limit or the monthly token quota was reached. |

Errors use the OpenAI format: `{"error":{"message":"…","type":"…","code":401}}`.

If `network.requireApiKey` is off, requests without a key run as an anonymous admin. Use this only on a private
network.

## Endpoints

### Without a key

| Method | Path | Notes |
|---|---|---|
| GET | `/health`, `/v1/health` | `{"status":"ok"}` (200) while the model server runs, otherwise 503. |

### Any valid key

Forwarded to llama-server's router. The `model` field picks the model, and the router loads it if needed and allowed.

| Path | Notes |
|---|---|
| `GET /v1/models` | Models with their status (`loaded`, `unloaded`, `loading`). |
| `POST /v1/chat/completions` | Text, images (`image_url` with data or http URLs) and video for models with a projector. Streaming supported. |
| `POST /v1/completions` | Raw completion. |
| `POST /v1/responses` | OpenAI Responses API (used by Codex). |
| `POST /v1/messages` | Anthropic Messages API (used by Claude Code through `claude-monah`). |
| `POST /v1/embeddings`, `/v1/rerank` | For models that support them. |
| `/tokenize`, `/detokenize`, `/apply-template`, `/completion`, `/infill`, `/embedding`, `/rerank`, `/reranking`, `/tts` | llama-server native endpoints. |
| `GET /props` | Model properties (modalities, context). |
| `POST /v1/images/generations`, `/v1/images/edits` | Image generation and editing through ComfyUI workflows (see below). |
| `POST /v1/3d/generations` | Image-to-3D (or text → image → 3D) through ComfyUI; returns a GLB. |
| `POST /v1/audio/transcriptions`, `/v1/audio/translations` | Speech to text with local models (Whisper, Parakeet, SenseVoice, Moonshine). |
| `POST /v1/audio/speech` | Text to speech with local voices (Kokoro, Kitten, Piper, Meta MMS). |
| `GET /v1/audio/voices` | Voices of each installed TTS model. |
| `GET /v1/generated/{name}` | Files returned with `response_format: "url"`. No key needed: the 128-bit random name is the credential, and files expire after `integrations.files.ttlMinutes`. |

### Admin keys only

| Method | Path | Notes |
|---|---|---|
| POST | `/models/load` | `{"model":"monah"}` |
| POST | `/models/unload` | `{"model":"monah"}` |
| GET | `/models/sse` | Router event stream. |
| GET | `/slots` | Slot state. |
| GET | `/metrics` | Prometheus metrics (if `server.enableMetrics`). |
| POST | `/props` | Change server properties. |

Other paths return 404, unless `network.exposeWebUi` is on: then llama.cpp's built-in web chat is also forwarded,
still behind the key.

## Models on /v1/models

`/v1/models` lists every model the key may use, from all runtimes. Each entry carries a `monah` block:

```json
{ "id": "z-image-turbo", "object": "model", "owned_by": "comfyui",
  "monah": { "kind": "image", "runtime": "comfyui", "title": "Z-Image Turbo", "endpoint": "/v1/images/generations" } }
```

| `kind` | Runtime | Endpoint |
|---|---|---|
| `chat`, `vision`, `omni` | llama.cpp | `/v1/chat/completions`, `/v1/responses`, `/v1/messages` |
| `embedding` | llama.cpp (`embeddings = true`) | `/v1/embeddings` |
| `rerank` | llama.cpp (`reranking = true`, `pooling = rank`) | `/v1/rerank` |
| `image`, `edit`, `3d`, `video`, `audio` | ComfyUI workflow | `/v1/images/*`, `/v1/3d/generations` |
| `stt`, `tts` | sherpa-onnx (in the app, CPU) | `/v1/audio/*` |

Embedding and reranker GGUFs (Jina, BGE, Qwen3-Embedding/Reranker, nomic, …) are detected when downloaded from the
Hugging Face page and get the right llama-server flags automatically.

## Images and 3D (ComfyUI)

Each served workflow (Workflows page) is a model id. Generic names (`dall-e-3`, `gpt-image-1`, empty) use the default
workflow for the task. Before a run, the workflow's model files are checked and **missing ones are downloaded into
ComfyUI's model folders** (`integrations.imageGen.autoDownloadModels`); the request waits up to
`downloadWaitMinutes`, then answers 503 with the progress while the download continues. ComfyUI Desktop is found and
started automatically when it is not running.

`POST /v1/images/generations` (JSON):

| Field | Notes |
|---|---|
| `model` | Workflow id, or a generic name. |
| `prompt` | Required. |
| `n` | 1–10 (batch size when the workflow has one, else repeated runs). |
| `size` | `WIDTHxHEIGHT`, e.g. `1024x1024`; `auto` keeps the workflow's size. |
| `response_format` | `b64_json` (default) or `url`. |
| `negative_prompt`, `seed`, `steps` | Optional extensions. |

`POST /v1/images/edits`: multipart (`image` or `image[]`, optional `mask`, `prompt`, …) or JSON with `images:
[{"image_url": "data:…" | "https://…"}]`. Remote URLs pointing at private networks are refused.

`POST /v1/3d/generations` (JSON): `image` (data URL, https URL or base64) or `prompt` (an image is made first with
`image_model`, default the default image workflow). Returns `{"data":[{"b64_json": "…", "format": "glb"}]}` or a URL.

Errors: 424 when model files are missing and automatic download is off, 503 (with `Retry-After`) while models download or VRAM is busy, 502 when ComfyUI is unreachable, 504 on
`jobTimeoutMinutes`.

## Speech (local)

Speech models run inside the app with sherpa-onnx; install them from **Integrations → Speech models** or the
Hugging Face page (types *Speech to text* / *Text to speech*). OpenAI names map to the default model: `whisper-1`,
`gpt-4o-transcribe`, `tts-1`, `tts-1-hd`, `gpt-4o-mini-tts`.

`POST /v1/audio/transcriptions` (multipart): `file` (wav, mp3, m4a, ogg, opus, flac, webm, mp4; non-WAV needs ffmpeg),
`model`, `language` (ISO code, empty = detect), `response_format` (`json`, `text`, `srt`, `vtt`, `verbose_json`).
`/v1/audio/translations` translates to English (Whisper models). Long audio is split at quiet points. The `usage` block
reports `{"type": "duration", "seconds": …}`.

`POST /v1/audio/speech` (JSON): `model`, `input`, `voice` (a model voice from `/v1/audio/voices`, or an OpenAI name
such as `alloy` or `nova`, mapped to a model voice), `speed` (0.25–4), `response_format` (`mp3` default, `opus`,
`aac`, `flac`, `wav`, `pcm` = 24 kHz s16le, like OpenAI; `X-Monah-Sample-Rate` gives the rate).

English voices without their own lexicon use the shared `lexicon-en-us.txt` (downloaded once); numbers, symbols and
acronyms are spelled out before synthesis.

## Memory management

Requests that load models go through the resource manager (`resources.*`, Resources page). When a request needs VRAM,
idle unpinned models are unloaded least-recently-used first and ComfyUI's cache is freed; models unloaded for a ComfyUI
job are loaded again afterwards. A request that cannot get memory within `resources.queueTimeoutSeconds` gets 503 with
`Retry-After`.

## What the gateway changes

- **`reasoning_effort` aliases.** Values a model rejects are rewritten (`network.reasoningEffortAliases`; by default
  medium→high, minimal→low, max→xhigh, because Qwen4 accepts only off/low/high/xhigh).
- **Streaming usage.** For `stream: true` the gateway adds `stream_options.include_usage: true`, so the final chunk
  carries token counts. Clients that didn't ask for it receive one extra chunk with `usage` and empty `choices`.
- **Allowed models.** A key limited to some models gets 403 for any other `model`.
- Hop-by-hop and auth headers are dropped. The router receives only the gateway's internal key.

## Usage accounting

Every request except `/v1/models`, `/models*` and `/props` is recorded in `data\usage.db`; failed requests (status
400 or above) are always recorded. Each row holds:

- time, user, model and endpoint;
- HTTP status (499 when the client disconnected);
- prompt and completion tokens (from the JSON body or the last SSE chunk);
- duration and client IP (from `X-Forwarded-For` / `CF-Connecting-IP` when `network.trustForwardedHeaders` is on);
- error text.

View it in **Usage** and per user, or export CSV/JSON. Monthly quotas use the same data.

## Examples

```bash
# chat, streaming
curl -N https://llm.example.com/v1/chat/completions \
  -H "Authorization: Bearer $MONAH_KEY" -H "Content-Type: application/json" \
  -d '{"model":"monah","stream":true,"reasoning_effort":"low","messages":[{"role":"user","content":"Hi"}]}'

# image input
curl https://llm.example.com/v1/chat/completions -H "Authorization: Bearer $MONAH_KEY" -H "Content-Type: application/json" \
  -d '{"model":"monah","messages":[{"role":"user","content":[{"type":"text","text":"What is in this picture?"},{"type":"image_url","image_url":{"url":"data:image/png;base64,…"}}]}]}'

# admin: load a model
curl -X POST http://127.0.0.1:8504/models/load -H "Authorization: Bearer $MONAH_ADMIN_KEY" -d '{"model":"monah-256k"}'
```

```python
from openai import OpenAI
client = OpenAI(base_url="https://llm.example.com/v1", api_key=os.environ["MONAH_KEY"])
r = client.chat.completions.create(model="monah", messages=[{"role": "user", "content": "Hello"}], reasoning_effort="high")
```
