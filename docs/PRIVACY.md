# Privacy policy

*Monah Server · 72Nation LLC · effective 4 December 2026*

Monah Server is a desktop app that runs AI models on your own computer. It has no accounts, no telemetry, no
analytics and no advertising. 72Nation LLC receives no data from the app.

## What stays on your computer

Everything the app stores is kept in `%USERPROFILE%\MonahServer` on your PC:

- settings;
- API users, kept only as key hashes;
- usage records (who called which model, token counts, timing);
- logs and backups;
- downloaded models.

Prompts, responses, audio, images and generated files are processed locally. They are not sent anywhere unless you
configure the app to use an outside service. Usage records hold no prompt text, and logs never contain API keys. Generated
files are deleted after the time you set (`integrations.files.ttlMinutes`).

## When the app connects to the internet

The app connects to these services only to do what you ask, or to keep itself up to date:

| Service | When | What is sent |
|---|---|---|
| GitHub (`api.github.com`, `github.com`) | Update checks and downloads of Monah Server and llama.cpp | A standard web request, with the app name and version in the User-Agent |
| Hugging Face (`huggingface.co`) | When you search for or download models | Your search terms. Your Hugging Face token, if you set one, goes only to huggingface.co |
| gyan.dev | ffmpeg updates | A standard web request |
| Microsoft (`aka.ms`), NVIDIA | Installer: the Visual C++ runtime; a link to driver downloads | A standard web request |
| Services you configure | ComfyUI, custom image or speech endpoints, and the agents you set up | What you send to them through the app |

You can turn off automatic update checks in **Help → Updates**. Without internet access, the app keeps working with
the models you already have.

## Your API server

When you expose the gateway to your network or the internet, requests from your users reach your PC. You control
those keys, quotas and logs. You are responsible for any data your own users send to your server.

## Support email

**Help → Email support** opens a message in your own email program. The message lists your app version, Windows
version and hardware, and you can edit it before sending. It never includes keys or logs unless you add them.

## Children

The app is a developer tool. It is not directed at children and collects no personal information from anyone.

## Changes and contact

Changes to this policy are published in this file, with a new effective date. Questions:
[ross@72nation.com](mailto:ross@72nation.com) · 72Nation LLC · [72nation.com](https://72nation.com)
