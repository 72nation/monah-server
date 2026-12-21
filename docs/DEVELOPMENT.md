# Development

## Prerequisites

- Windows 11 (or 10 19041+) x64.
- .NET 10 SDK (`C:\Program Files\dotnet\dotnet.exe`). The NuGet restore brings Windows App SDK 2.7, Microsoft.Data.Sqlite
  and System.Security.Cryptography.ProtectedData.
- llama.cpp (router mode needs a build with `--models-preset`). The default path is
  `%USERPROFILE%\MonahServer\llama.cpp`; the installer and **Help → Updates** install the right build for your GPU.
- `nvidia-smi` on PATH, for GPU monitoring.
- Python 3 with Pillow, for the generator scripts in `tools/` and `installer/`.
- Inno Setup 6, to build the installer (`tools\release.ps1`).
- Optional: ComfyUI Desktop (images, edits, 3D). Speech runs inside the app (sherpa-onnx); no extra server.

## Project layout

See [AGENTS.md](../AGENTS.md#repository-layout) for the folder map and
[CODE-REFERENCE.md](CODE-REFERENCE.md) for every type and member.

## Build

```powershell
powershell -File tools\build.ps1        # Release x64, errors only (-All for every line)
# or
dotnet build src\MonahServer -c Release -p:Platform=x64
```

Output: `src\MonahServer\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\MonahServer.exe` (self-contained,
unpackaged). Use the build output, not `dotnet publish`: publishing unpackaged WinUI drops the `.xbf` and `.pri` files.

The project sets `NoWarn` for CS8618, CA1416 and WMC1501. The XAML compiler sometimes reports
`WMC9999 Object reference not set` together with a real C# error: fix the C# errors first and it goes away.

## Run and deploy

```powershell
powershell -File tools\deploy.ps1              # build, stop the running app, mirror to %USERPROFILE%\MonahServer\app, start
powershell -File tools\deploy.ps1 -NoLaunch    # same, without starting
```

The installed copy is what **Start with Windows** and the shortcuts start (`MonahServer.exe --tray`). Data in
`%USERPROFILE%\MonahServer` is never touched by a deploy. For a separate dev instance, stop the installed one first:
only one instance runs, because of the single-instance mutex.

### First setup on a new PC

1. `tools\deploy.ps1`.
2. In the app, set **Settings → Server → llama-server.exe** and the models.ini path, or let v1's settings migrate.
3. Create your admin user in **API Users**, or import an existing key once:
   ```powershell
   powershell -File tools\import-secrets.ps1 -MasterKeyFile "<path>" -HfTokenFile "<path>"
   ```
   The script stops the app, hashes the key into `users.json`, DPAPI-encrypts the token into `monah.json`, and never
   prints either. The app itself never reads those files.
4. **Settings → Network and security → Create or update rule** adds the firewall rule (asks for admin rights).

## Testing

There is no automated test project. Each change is verified end to end:

1. **Build** with no errors: `tools\build.ps1`.
2. **Deploy** and check startup: `logs\monah-YYYYMMDD.log` shows `Gateway listening` and llama-server `model loaded`,
   and there is no `logs\crash.log`.
3. **API.** Read the key into a variable; never print it:
   ```powershell
   $k = Read-Host -AsSecureString | ConvertFrom-SecureString -AsPlainText   # or read your key file into $k
   Invoke-WebRequest http://127.0.0.1:8504/v1/models -Headers @{Authorization="Bearer $k"} -UseBasicParsing | % StatusCode   # 200
   Invoke-WebRequest http://127.0.0.1:8504/v1/models -UseBasicParsing   # 401
   ```
   Also check chat (streaming and not), image input, `reasoning_effort` medium (aliased), admin-only paths with a user
   key (403), and the public URL.
4. **Usage:** the request appears in **Usage** and on the user's card.
5. **UI:**
   - screenshots with `tools\snap.ps1`, and `tools\click.ps1 -Name "<nav item>"` to switch pages;
   - check widths of 1360, 760 and 480 px (resize with `MoveWindow`), Hebrew (RTL), a light and a dark theme, and
     interface sizes of 80% and 115%.
6. **Docs:** `python tools\gen-docs.py`, then update PAGES, USER-GUIDE, API and CHANGELOG as needed.

After building, run `pwsh -NoProfile -File tools/test-placement.ps1` with PowerShell 7.6 or newer. It exercises the compiled planner with synthetic device lists, reserves, manual settings and fallback cases. For a live test use an isolated router and a local GGUF, verify generated device choices and memory use during generation, then confirm the saved INI hash is unchanged.

## Localization

- Strings live in `src/MonahServer/Assets/i18n/<code>.json`: flat keys, `//` comments allowed, `{0}` placeholders.
  English is the fallback for any missing key.
- Key prefixes:

  | Prefix | Used for |
  |---|---|
  | `nav.` | Navigation |
  | `dash.` | Dashboard |
  | `models.`, `editor.`, `opt.` | Models page, model editor, model options (generated) |
  | `group.` | Option groups |
  | `hub.` | Hugging Face |
  | `users.`, `custom.` | API users, custom keys |
  | `usage.`, `range.` | Usage page and its time ranges |
  | `play.` | Playground |
  | `agents.`, `agent.<id>.desc` | Agents |
  | `integ.` | Integrations |
  | `logs.` | Logs |
  | `settings.` | Settings section titles and buttons |
  | `set.<key>`, `set.<key>.desc` | Setting rows |
  | `notify.<event>` | Notification events |
  | `theme.`, `state.`, `status.`, `common.`, `tray.`, `about.` | Shared strings |

- After adding option keys run `python tools\gen-option-strings.py`. Then add the Hebrew strings to `he.json`.
- To check that the files match:
  ```powershell
  python -c "import json,re;L=lambda p:json.loads(re.sub(r'^\s*//.*$','',open(p,encoding='utf-8').read(),flags=re.M));e=L('src/MonahServer/Assets/i18n/en.json');h=L('src/MonahServer/Assets/i18n/he.json');print(set(e)-set(h) or 'ok')"
  ```
- RTL: `Loc.Flow` sets `FlowDirection` on the window root. Panels mirror automatically. Code, URLs and the log view
  are forced LTR.

## Adding features

See the task table in [AGENTS.md](../AGENTS.md#common-tasks). Checklist for any user-visible change:

- [ ] Strings in `en.json` and `he.json`.
- [ ] A setting in `AppConfig` (with `///`), a row in `SettingsPage`, and handling of old configs (missing fields get defaults).
- [ ] Responsive: no fixed widths; verified at 480 px and in RTL.
- [ ] Theme brushes only: no literal colors.
- [ ] Notifications through `Notifier.Event` for configurable events.
- [ ] Docs updated and `tools\gen-docs.py` re-run.
- [ ] `CHANGELOG.md` entry.

## Release

Releases are automatic. See [AGENTS.md](../AGENTS.md#releases-and-versions) for the full rules.

1. Once per clone: `powershell -File tools\setup-dev.ps1` (git hooks).
2. Commit with Conventional Commits: `fix: …` (1.4.2 → 1.4.3), `feat: …` (→ 1.5.0), `feat!: …` or a
   `BREAKING CHANGE:` footer (→ 2.0.0). `docs:`, `chore:`, `ci:`, `refactor:` and `test:` don't release.
3. Push to `main`. The **Release** workflow:
   - plans the version (`python tools/version.py plan` shows the same locally);
   - builds the installer on Windows (`tools\release.ps1`);
   - tests it on clean Windows Server 2022 and 2025 runners (`test-release.yml`);
   - commits the version (csproj, installer), a `docs/CHANGELOG.md` entry made from the commit messages and the
     **Latest release** blocks in `README.md` and `docs/USER-GUIDE.md` (between `<!-- release:start -->` and
     `<!-- release:end -->`; never edit them by hand), tags `vX.Y.Z` and publishes the release with
     `MonahServer-X.Y.Z-Setup.exe` and its `.sha256`;
   - submits the new version to winget (needs the `WINGET_TOKEN` secret) and refreshes the wiki.
4. `git pull` to get the release commit.

To force a release, use **Actions → Release → Run workflow** and pick patch, minor or major. To write the changelog
yourself, add a `## X.Y.Z` entry and set `<Version>` with `python tools/version.py apply X.Y.Z` in the same push;
the workflow releases that version as is.

`powershell -File tools\release.ps1` builds the same installer locally into `release\`. Never commit secrets,
`bin/`, `obj/`, `installer/stage/` or `release/` (see `.gitignore`).
