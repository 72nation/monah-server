"""Writes the winget manifests (microsoft/winget-pkgs) for a Monah Server release.

  python tools/winget.py <version> <installer-url> <sha256> [out-dir]

Output: <out-dir>/manifests/7/72Nation/MonahServer/<version>/ with the version, installer and en-US locale
manifests (schema 1.10.0). The release workflow submits new versions with wingetcreate (WINGET_TOKEN secret).
"""
import os
import sys

ID = '72Nation.MonahServer'
SCHEMA = '1.10.0'
REPO = 'https://github.com/72nation/monah-server'
HEAD = '# yaml-language-server: $schema=https://aka.ms/winget-manifest.{kind}.{schema}.schema.json\n\n'


def manifests(version, url, sha):
    common = f'PackageIdentifier: {ID}\nPackageVersion: {version}\n'
    yield f'{ID}.yaml', HEAD.format(kind='version', schema=SCHEMA) + common + f'DefaultLocale: en-US\nManifestType: version\nManifestVersion: {SCHEMA}\n'
    yield f'{ID}.installer.yaml', HEAD.format(kind='installer', schema=SCHEMA) + common + f'''MinimumOSVersion: 10.0.19041.0
InstallerType: inno
Scope: machine
InstallModes:
- interactive
- silent
- silentWithProgress
UpgradeBehavior: install
ProductCode: '{{6F1C2B7A-72A0-4E5D-9C1E-6D6F6E616831}}_is1'
ReleaseDate: {os.environ.get('RELEASE_DATE', '')}
AppsAndFeaturesEntries:
- DisplayName: Monah Server
  Publisher: 72Nation LLC
  ProductCode: '{{6F1C2B7A-72A0-4E5D-9C1E-6D6F6E616831}}_is1'
Installers:
- Architecture: x64
  InstallerUrl: {url}
  InstallerSha256: {sha.upper()}
ManifestType: installer
ManifestVersion: {SCHEMA}
'''.replace('ReleaseDate: \n', '')
    yield f'{ID}.locale.en-US.yaml', HEAD.format(kind='defaultLocale', schema=SCHEMA) + common + f'''PackageLocale: en-US
Publisher: 72Nation LLC
PublisherUrl: https://72nation.com
PublisherSupportUrl: {REPO}/issues
Author: Andre Ross
PackageName: Monah Server
PackageUrl: {REPO}
License: MIT
LicenseUrl: {REPO}/blob/main/LICENSE
Copyright: Copyright (c) 2026 Andre Ross, 72Nation LLC
CopyrightUrl: {REPO}/blob/main/LICENSE
ShortDescription: The local AI server for llama.cpp, with a Windows app to manage models, API keys, usage, speech, images and coding agents.
Description: |-
  Monah Server runs llama.cpp models on your own GPUs behind an authenticated, OpenAI-compatible API.
  The installer detects your GPU and installs the matching llama.cpp build (CUDA, Vulkan or CPU), the CUDA runtime and ffmpeg.
  The app gives every llama-server option a UI, downloads GGUF models from Hugging Face, issues API keys with quotas and rate limits,
  logs usage, runs local speech to text and text to speech, serves ComfyUI images and 3D on the same API,
  manages VRAM between models, and sets up coding agents such as opencode, Codex, pi and Claude Code in one click.
Moniker: monah-server
Tags:
- ai
- gguf
- inference
- llama-cpp
- llm
- local-ai
- openai-api
- self-hosted
- server
- speech-to-text
- text-to-speech
- comfyui
ReleaseNotesUrl: {REPO}/releases/tag/v{version}
Documentations:
- DocumentLabel: Wiki
  DocumentUrl: {REPO}/wiki
ManifestType: defaultLocale
ManifestVersion: {SCHEMA}
'''


def main(argv):
    if len(argv) < 3:
        sys.exit(__doc__)
    version, url, sha = argv[:3]
    out = os.path.join(argv[3] if len(argv) > 3 else '.', 'manifests', '7', '72Nation', 'MonahServer', version)
    os.makedirs(out, exist_ok=True)
    for name, text in manifests(version, url, sha):
        with open(os.path.join(out, name), 'w', encoding='utf-8', newline='\n') as f:
            f.write(text)
    print(out)


if __name__ == '__main__':
    main(sys.argv[1:])
