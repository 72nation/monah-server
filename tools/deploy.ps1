<#
.SYNOPSIS
  Builds Monah Server (Release x64) and installs it to %USERPROFILE%\MonahServer\app (the autostart and shortcut target).

.DESCRIPTION
  Unpackaged WinUI 3 needs the full build output (.xbf, .pri, Assets), so this mirrors the build folder
  rather than using `dotnet publish`. The running app is stopped first; its job object also stops
  llama-server. Data in %USERPROFILE%\MonahServer (config, users, usage, logs) is never touched.

.PARAMETER NoLaunch  Don't start the app after deploying.
.PARAMETER Dest      Install folder (default %USERPROFILE%\MonahServer\app).
#>
param([switch]$NoLaunch, [string]$Dest = (Join-Path $env:USERPROFILE 'MonahServer\app'))
$ErrorActionPreference = 'Stop'
$proj = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\MonahServer'
$out = Join-Path $proj 'bin\x64\Release\net10.0-windows10.0.26100.0\win-x64'

& 'C:\Program Files\dotnet\dotnet.exe' build $proj -c Release -p:Platform=x64 -nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

Get-Process MonahServer -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process llama-server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '*llama.cpp*' } | Stop-Process -Force
Start-Sleep 2
robocopy $out $Dest /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
if (-not $NoLaunch) { Start-Process (Join-Path $Dest 'MonahServer.exe') }
"deployed to $Dest"
exit 0
