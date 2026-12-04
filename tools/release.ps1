# Builds a Monah Server release: Release build, docs, staged app, branded installers and checksums.
#   powershell -File tools\release.ps1         -> release\MonahServer-<version>-Setup.exe (+ .sha256)
#   powershell -File tools\release.ps1 -Store  -> also release\MonahServer-<version>-Store-Setup.exe (+ .sha256):
#                                                 the Microsoft Store variant, which downloads nothing during setup
# The version comes from <Version> in src\MonahServer\MonahServer.csproj (single source of truth).
#
# Code signing (needed for the Microsoft Store, recommended everywhere): set
#   MONAH_SIGN_PFX       path to a .pfx code-signing certificate (from a CA in the Microsoft Trusted Root Program)
#   MONAH_SIGN_PASSWORD  its password
# and every .exe/.dll in the app and both installers are signed (SHA-256, RFC 3161 timestamp). Unset: unsigned.
param([string]$Brand = "$env:USERPROFILE\Pictures\72nation\brand", [switch]$Store)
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

# 5. signing (optional)
$signtool = $null
if ($env:MONAH_SIGN_PFX -and (Test-Path $env:MONAH_SIGN_PFX)) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $signtool) { Pop-Location; throw 'MONAH_SIGN_PFX is set but signtool.exe (Windows SDK) was not found' }
}
function Invoke-Sign([string[]]$Files) {
    if (-not $signtool -or -not $Files) { return }
    for ($i = 0; $i -lt $Files.Count; $i += 50) {
        $batch = $Files[$i..([math]::Min($i + 49, $Files.Count - 1))]
        & $signtool sign /fd SHA256 /td SHA256 /tr http://timestamp.digicert.com /f $env:MONAH_SIGN_PFX /p $env:MONAH_SIGN_PASSWORD /q @batch
        if ($LASTEXITCODE -ne 0) { throw "signtool failed ($LASTEXITCODE)" }
    }
}
if ($signtool) {
    Write-Host 'Signing the app files'
    Invoke-Sign @(Get-ChildItem $stage -Recurse -Include *.exe, *.dll | ForEach-Object FullName)
}

# 6. compile
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { Pop-Location; throw 'Inno Setup 6 is not installed (winget install JRSoftware.InnoSetup)' }
$builds = @(@{ Name = "MonahServer-$version-Setup.exe"; Args = @() })
if ($Store) {
    $vc = Join-Path $root 'installer\redist\vc_redist.x64.exe'
    if (-not (Test-Path $vc)) {
        New-Item -ItemType Directory -Force (Split-Path $vc) | Out-Null
        Invoke-WebRequest https://aka.ms/vs/17/release/vc_redist.x64.exe -OutFile $vc -UseBasicParsing
    }
    $builds += @{ Name = "MonahServer-$version-Store-Setup.exe"; Args = @('/DStoreBuild') }
}
foreach ($b in $builds) {
    & $iscc /Q "/DAppVersion=$version" "/DStage=stage\app" @($b.Args) MonahServer.iss
    if ($LASTEXITCODE -ne 0) { Pop-Location; throw "ISCC failed ($LASTEXITCODE) for $($b.Name)" }
}
Pop-Location

# 7. sign the installers, then checksums (the in-app updater and winget verify them)
foreach ($b in $builds) {
    $setup = Join-Path $root "release\$($b.Name)"
    Invoke-Sign @($setup)
    $hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($b.Name)" | Set-Content "$setup.sha256" -Encoding ascii
    $size = [math]::Round((Get-Item $setup).Length / 1MB, 1)
    Write-Host "release\$($b.Name) ($size MB) sha256 $hash$(if ($signtool) { ' (signed)' })"
}
