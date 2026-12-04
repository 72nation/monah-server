# Security

How Monah Server protects keys, secrets and the machine it runs on, and what to check before exposing it.
Report security problems privately to **ross@72nation.com** (72Nation LLC), not in public issues.

## Secrets

| What | Where | How it is stored |
|---|---|---|
| API keys | `config\users.json` | SHA-256 hash only. The key is shown once when created or regenerated; `keyPreview` keeps 8 + 4 characters for display. |
| Internal router key | `config\internal.key` | Random, used only between the gateway and llama-server on loopback. |
| Hugging Face token, custom endpoint keys | `config\monah.json` | DPAPI (CurrentUser, entropy `MonahServer.v2`): only this Windows user on this PC can decrypt them. |
| Agent keys | Each agent's own config file (opencode, Codex, pi, …) or the `claude-monah.cmd` launcher | Plain text, as the agent requires. Each agent gets its own API user, so a leaked key can be disabled alone. |

The app never reads key text files; one-time imports use `tools\import-secrets.ps1`. Backups (`Settings → Data`)
contain `monah.json` with its secrets still DPAPI-encrypted, so they only decrypt for the same Windows user; API users
are included only when you choose them, and only as hashes. Logs never contain keys or authorization headers.

## Network exposure

- The gateway listens on `network.host` (default `0.0.0.0`) and `network.port` (8504). The firewall rule
  **Monah Server** opens the port. Use **Settings → Network** to bind to `127.0.0.1` for local-only use.
- llama-server listens on `127.0.0.1` only, behind the internal key. ComfyUI is reached on loopback.
- Every API path requires a key (`network.requireApiKey`), except:
  - `/health`;
  - `/v1/generated/{name}`, where the 128-bit random name acts as the credential. These files expire after
    `integrations.files.ttlMinutes`.
- Admin-only paths (`/models/load`, `/models/unload`, `/slots`, `/metrics`, `POST /props`) return 403 for non-admin
  keys.
- **Behind a reverse proxy** (Cloudflare, nginx), `network.trustForwardedHeaders` makes usage logs show the real
  client IP. Turn it off when clients connect directly: otherwise a client can forge `X-Forwarded-For`.
- `network.exposeWebUi` forwards llama.cpp's web chat, still behind a key. Leave it off unless you need it.

## Request handling

- **Image URLs** sent to `/v1/images/edits` or `/v1/3d/generations` are fetched only from public addresses.
  Loopback, private, link-local and multicast ranges are refused, which prevents server-side request forgery into
  your LAN.
- **Uploads** have size limits (`integrations.speech.maxAudioMinutes` for audio; the gateway's request body limit
  for the rest).
- **Limits per key:** rate limits, concurrency limits, monthly token quotas and allowed-model lists. A key limited to
  some models gets 403 for the others.

## Downloads and updates

- **Model downloads** come from huggingface.co over HTTPS. The Hugging Face token is sent only to `huggingface.co`
  and its subdomains, never to the CDNs that downloads redirect to.
- **App updates** come from the GitHub releases of `updates.appRepo`:
  - the installer is checked against its published `.sha256` before it runs;
  - set `updates.autoInstallApp` to false to approve each version yourself.
- **llama.cpp updates** come from the official `ggml-org/llama.cpp` releases:
  - the previous build is kept as `llama.cpp.backup`;
  - it is restored automatically if the new build does not start.
- **ffmpeg** comes from gyan.dev release builds. Only a copy Monah Server installed is ever replaced.

## Repository automation

- Releases, the wiki and download stats run in GitHub Actions with the built-in `GITHUB_TOKEN`; no personal tokens
  are stored in the repository.
- The **Maintenance** workflow uses Claude Code (repository secret `CLAUDE_CODE_OAUTH_TOKEN`, a Claude subscription
  token) or OpenAI Codex (secret `OPENAI_API_KEY`):
  - Claude gets a read-only GitHub token and a fixed tool list (read, search, edit files; no `git commit` or `push`);
    Codex runs in a sandbox (`:read-only` for reviews and issues, `:workspace` for fixes) without the GitHub token;
  - a separate job opens a pull request from its patch;
  - it never pushes to `main` or merges;
  - issue and pull request text is passed to it as data, and its replies never ask for keys.
- Pull requests from forks get no secrets, so they are not reviewed automatically.

## Agents

Configuring an agent writes into that agent's config file. A backup goes to `agents\backups` first. Nothing else in
those files is changed. Claude Code gets a separate `claude-monah` command, and your normal `claude` is untouched.

## Checklist before exposing the server to the internet

1. Put it behind HTTPS (reverse proxy or tunnel); never expose port 8504 directly.
2. Give every person and agent their own key; disable keys you don't use.
3. Set quotas and rate limits on keys that leave your machine.
4. Leave `network.exposeWebUi` off.
5. Match `network.trustForwardedHeaders` to your setup (on only behind a proxy).
6. Keep automatic updates on.
