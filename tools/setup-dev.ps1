# One-time setup of a Monah Server clone on a dev PC: enables the repo's git hooks.
#   commit-msg : Conventional Commits (feat/fix/... decide the next MAJOR.FEATURES.FIXES version)
#   pre-push   : tools/version.py check + a Release build
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
git -C $root config core.hooksPath tools/hooks
Write-Host 'Git hooks enabled (tools/hooks). Commit with: feat: ..., fix: ..., docs: ..., feat!: ... for breaking changes.'
