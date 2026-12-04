<#
.SYNOPSIS
  One-time import of existing secrets into Monah Server's own config. Never prints a secret.

.DESCRIPTION
  - Master key: added to config\users.json as an Admin API user with a custom key ("Owner (master key)").
    Only the SHA-256 hash and a short preview are stored, so clients already using that key keep working.
  - Hugging Face token: DPAPI-encrypted (current Windows user, entropy "MonahServer.v2") into
    config\monah.json -> huggingFace.token.

  The app itself never reads these text files. After this script runs, you can delete or move them.
  Stop Monah Server first (the script does it for you), then start it again.

.EXAMPLE
  powershell -File tools\import-secrets.ps1 -MasterKeyFile "C:\path\master.txt" -HfTokenFile "C:\path\hf.txt"
#>
param(
    [string]$MasterKeyFile,
    [string]$HfTokenFile,
    [string]$OwnerName = 'Owner (master key)'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

$data = Join-Path $env:USERPROFILE 'MonahServer\config'
New-Item -ItemType Directory -Force $data | Out-Null
$usersFile = Join-Path $data 'users.json'
$configFile = Join-Path $data 'monah.json'

function Read-Secret([string]$path) {
    if (-not $path) { return $null }
    if (-not (Test-Path $path)) { throw "Not found: $path" }
    $v = ([IO.File]::ReadAllText($path)).Trim()
    if ($v.Length -eq 0) { throw "Empty file: $path" }
    return $v
}
function Get-Sha256Hex([string]$s) {
    $sha = [Security.Cryptography.SHA256]::Create()
    -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($s)) | ForEach-Object { $_.ToString('x2') })
}
function Protect-Dpapi([string]$s) {
    $entropy = [Text.Encoding]::UTF8.GetBytes('MonahServer.v2')
    $bytes = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($s), $entropy, 'CurrentUser')
    [Convert]::ToBase64String($bytes)
}

$running = Get-Process MonahServer -ErrorAction SilentlyContinue
if ($running) { "Stopping Monah Server..."; $running | Stop-Process -Force; Start-Sleep 2 }

$master = Read-Secret $MasterKeyFile
if ($master) {
    # Key files often carry a label or notes: use the single line that looks like a key (no spaces, 16+ chars).
    $candidates = @($master -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -ge 16 -and $_ -notmatch '\s' })
    if ($candidates.Count -ne 1) { throw "Expected exactly one key-like line (no spaces, 16+ characters) in the master key file, found $($candidates.Count)." }
    $master = $candidates[0]
    if ($master.Length -lt 16) { throw 'The master key is shorter than 16 characters; Monah Server refuses such custom keys.' }
    $users = @()
    # Windows PowerShell 5.1 returns a JSON array as one object: unroll it.
    if (Test-Path $usersFile) { $users = @((Get-Content $usersFile -Raw | ConvertFrom-Json) | ForEach-Object { $_ }) }
    $hash = Get-Sha256Hex $master
    # Non-ASCII built from code points: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
    $ell = [string][char]0x2026; $dots = ([string][char]0x2022) * 4
    $preview = if ($master.Length -le 10) { $dots } else { $master.Substring(0, 8) + $ell + $master.Substring($master.Length - 4) }
    $existing = $users | Where-Object { $_.keyHash -eq $hash -or $_.name -eq $OwnerName } | Select-Object -First 1
    if ($existing) {
        $existing.keyHash = $hash; $existing.keyPreview = $preview; $existing.customKey = $true; $existing.role = 0; $existing.enabled = $true
        "Updated API user '$($existing.name)'."
    } else {
        $users += [pscustomobject]@{
            id = ([guid]::NewGuid().ToString('N')).Substring(0, 12); name = $OwnerName
            description = 'Imported master key (full permissions). Rotate when all clients use generated keys.'
            kind = 'person'; role = 0; keyHash = $hash; keyPreview = $preview; customKey = $true; enabled = $true
            createdAt = (Get-Date).ToString('o'); expiresAt = $null; lastUsedAt = $null; lastIp = $null
            allowedModels = @(); rateLimitPerMinute = 0; maxConcurrent = 0; monthlyTokenQuota = 0
            color = '#F59E0B'; notes = 'Added by tools\import-secrets.ps1'
        }
        "Added API user '$OwnerName' (Admin, custom key)."
    }
    $json = ConvertTo-Json -InputObject @($users) -Depth 6
    [IO.File]::WriteAllText($usersFile, $json, (New-Object Text.UTF8Encoding $false))
}

$hf = Read-Secret $HfTokenFile
if ($hf) {
    $tok = @($hf -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^hf_\S+$' })
    if ($tok.Count -ge 1) { $hf = $tok[0] } elseif ($hf -match '\s') { throw 'No hf_… token line found in the Hugging Face token file.' }
    $cfg = if (Test-Path $configFile) { Get-Content $configFile -Raw | ConvertFrom-Json } else { [pscustomobject]@{} }
    if (-not $cfg.PSObject.Properties['huggingFace']) { $cfg | Add-Member huggingFace ([pscustomobject]@{}) }
    if ($cfg.huggingFace.PSObject.Properties['token']) { $cfg.huggingFace.token = (Protect-Dpapi $hf) }
    else { $cfg.huggingFace | Add-Member token (Protect-Dpapi $hf) }
    [IO.File]::WriteAllText($configFile, ($cfg | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
    "Hugging Face token stored (encrypted) in monah.json."
}
$master = $null; $hf = $null
"Done. Start Monah Server again."
