# Builds a Monah Server release: Release build, docs, staged app, branded installer and checksum.
#   powershell -File tools\release.ps1            -> release\MonahServer-<version>-Setup.exe (+ .sha256)
# The version comes from <Version> in src\MonahServer\MonahServer.csproj (single source of truth).
param([string]$Brand = "$env:USERPROFILE\Pictures\72nation\brand")
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$proj = Join-Path $root 'src\MonahServer'
[xml]$csproj = Get-Content (Join-Path $proj 'MonahServer.csproj')
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw 'No <Version> in the csproj' }
Write-Host "Monah Server $version"

# 1. build
& powershell -NoProfile -File (Join-Path $PSScriptRoot 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$out = Join-Path $proj 'bin\x64\Release\net10.0-windows10.0.26100.0\win-x64'

# 2. docs
& python (Join-Path $PSScriptRoot 'gen-docs.py') | Out-Null

# 3. stage the app (no debug symbols), with the docs the Help page links to
$stage = Join-Path $root 'installer\stage\app'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
robocopy $out $stage /MIR /XF *.pdb /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
New-Item -ItemType Directory -Force (Join-Path $stage 'docs') | Out-Null
Copy-Item (Join-Path $root 'docs\*.md') (Join-Path $stage 'docs') -Force
Copy-Item (Join-Path $root 'README.md') $stage -Force
if (Test-Path (Join-Path $root 'LICENSE')) { Copy-Item (Join-Path $root 'LICENSE') $stage -Force }

# 4. installer branding from the 72Nation brand folder (the app icon itself is not changed)
Push-Location (Join-Path $root 'installer')
if (Test-Path $Brand) {
    & python make-assets.py $Brand assets
    if ($LASTEXITCODE -ne 0) { Pop-Location; throw 'Brand assets failed' }
} elseif (-not (Test-Path 'assets\wizard.bmp')) { Pop-Location; throw "No brand folder ($Brand) and no committed installer\assets" }
else { Write-Host 'Using the committed installer\assets (brand folder not found)' }

# 5. compile
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { Pop-Location; throw 'Inno Setup 6 is not installed (winget install JRSoftware.InnoSetup)' }
& $iscc /Q "/DAppVersion=$version" "/DStage=stage\app" MonahServer.iss
$code = $LASTEXITCODE
Pop-Location
if ($code -ne 0) { throw "ISCC failed ($code)" }

# 6. checksum (the in-app updater verifies it)
$setup = Join-Path $root "release\MonahServer-$version-Setup.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  MonahServer-$version-Setup.exe" | Set-Content "$setup.sha256" -Encoding ascii
$size = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "release\MonahServer-$version-Setup.exe ($size MB) sha256 $hash"
