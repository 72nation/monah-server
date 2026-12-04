# Builds Monah Server (Release, x64) and prints only errors. Usage: tools\build.ps1 [-All]
param([switch]$All)
$proj = Join-Path $PSScriptRoot "..\src\MonahServer"
Push-Location $proj
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "C:\Program Files\dotnet\dotnet.exe" }
$out = & $dotnet build -c Release -p:Platform=x64 2>&1
$code = $LASTEXITCODE
Pop-Location
$lines = $out | Select-String -Pattern "error|Build succeeded" | ForEach-Object { ($_.Line -replace '\[C:[^\]]*\]','' -replace [regex]::Escape((Resolve-Path $proj).Path + '\'),'').Trim() } | Sort-Object -Unique
if ($All) { $lines } else { $lines | Select-Object -First 60 }
if ($code -ne 0) { exit 1 }
