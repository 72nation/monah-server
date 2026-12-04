<#
  Monah Server: dependency setup, run by the installer (Monah Server 1.0.0, 72Nation LLC).

  -Mode resolve  Detects the hardware and what is already installed, and writes the plan (key=value lines) to -Out:
                 gpu, vendor, driver, variant, need_driver, llama_tag, llama_url, cudart_url, ffmpeg_url, vcredist_url.
                 A URL is empty when that item is already present.
  -Mode install  Extracts the downloads the installer saved in -Dir (llama.zip, cudart.zip, ffmpeg.zip) into the data folder
                 (%USERPROFILE%\MonahServer) and points the config at them. Existing installs are kept as .backup.

  It never prints keys or reads secrets. The app keeps everything updated afterwards (Help → Updates).
#>
param(
    [ValidateSet('resolve', 'install')][string]$Mode = 'resolve',
    [string]$Out = "$env:TEMP\monah-plan.ini",
    [string]$Dir = $env:TEMP,
    [string]$Log = "$env:TEMP\monah-setup.log"
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$Data = Join-Path $env:USERPROFILE 'MonahServer'
$ConfigFile = Join-Path $Data 'config\monah.json'
$Ua = @{ 'User-Agent' = 'MonahServer-Setup/1.0.0'; 'Accept' = 'application/vnd.github+json' }
# CI runners share IPs and hit the anonymous API limit (403): authenticate when a token is in the environment.
$ghToken = if ($env:GH_TOKEN) { $env:GH_TOKEN } else { $env:GITHUB_TOKEN }
if ($ghToken) { $Ua['Authorization'] = "Bearer $ghToken" }

function Write-Log([string]$m) { Add-Content -Path $Log -Value ("{0:HH:mm:ss} {1}" -f (Get-Date), $m) -Encoding utf8 }

function Read-Config {
    if (-not (Test-Path $ConfigFile)) { return $null }
    try { return Get-Content $ConfigFile -Raw -Encoding utf8 | ConvertFrom-Json } catch { return $null }
}

function Get-Gpus {
    $gpus = @()
    $driver = $null
    $smi = (Get-Command nvidia-smi -ErrorAction SilentlyContinue).Source
    if (-not $smi -and (Test-Path "$env:WINDIR\System32\nvidia-smi.exe")) { $smi = "$env:WINDIR\System32\nvidia-smi.exe" }
    if ($smi) {
        try {
            foreach ($l in (& $smi --query-gpu=name,memory.total,driver_version --format=csv,noheader,nounits)) {
                $c = $l.Split(',') | ForEach-Object { $_.Trim() }
                if ($c.Count -ge 3) { $gpus += [pscustomobject]@{ Name = $c[0]; Vendor = 'nvidia'; MiB = [double]$c[1] }; $driver = $c[2] }
            }
        } catch { Write-Log "nvidia-smi failed: $($_.Exception.Message)" }
    }
    foreach ($v in Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue) {
        $n = "$($v.Name)"
        if ($gpus.Name -contains $n) { continue }
        $vendor = if ($n -match 'NVIDIA') { 'nvidia' } elseif ($n -match 'AMD|Radeon') { 'amd' } elseif ($n -match 'Intel') { 'intel' } else { 'other' }
        if ($vendor -eq 'nvidia' -and ($gpus | Where-Object Vendor -eq 'nvidia')) { continue }
        if ($vendor -eq 'other') { continue }
        $gpus += [pscustomobject]@{ Name = $n; Vendor = $vendor; MiB = [math]::Round(([double]$v.AdapterRAM) / 1MB) }
    }
    return @{ Gpus = $gpus; Driver = $driver }
}

function Resolve-Plan {
    $hw = Get-Gpus
    $nv = @($hw.Gpus | Where-Object Vendor -eq 'nvidia')
    $variant = 'cpu'
    $needDriver = $false
    if ($nv.Count -gt 0) {
        if ($hw.Driver) { $variant = if ([double]($hw.Driver.Split('.')[0]) -ge 580) { 'cuda-13.5' } else { 'cuda-12.4' } }
        else { $needDriver = $true; $variant = 'vulkan' }   # usable until the NVIDIA driver is installed; the app switches later
    } elseif (@($hw.Gpus | Where-Object { $_.Vendor -in 'amd', 'intel' }).Count -gt 0) { $variant = 'vulkan' }

    $plan = [ordered]@{
        gpu = ($hw.Gpus | ForEach-Object Name) -join '; '
        vendor = if ($nv.Count) { 'nvidia' } elseif ($hw.Gpus.Count) { $hw.Gpus[0].Vendor } else { 'none' }
        driver = "$($hw.Driver)"
        variant = $variant
        need_driver = if ($needDriver) { '1' } else { '0' }
        llama_tag = ''; llama_url = ''; cudart_url = ''; ffmpeg_url = ''; vcredist_url = ''
    }

    # llama.cpp: skip when the configured llama-server exists (the app updates it)
    $cfg = Read-Config
    $configured = if ($cfg -and $cfg.server.llamaServerPath) { $cfg.server.llamaServerPath } else { Join-Path $Data 'llama.cpp\llama-server.exe' }
    if (-not (Test-Path $configured)) {
        try {
            $rels = Invoke-RestMethod -Headers $Ua -Uri 'https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10' -TimeoutSec 30
            foreach ($r in $rels) {
                if ($r.tag_name -notmatch '^b\d+$') { continue }
                $zip = $r.assets | Where-Object name -eq "llama-$($r.tag_name)-bin-win-$variant-x64.zip" | Select-Object -First 1
                if (-not $zip) { continue }
                $plan.llama_tag = $r.tag_name
                $plan.llama_url = $zip.browser_download_url
                if ($variant -like 'cuda-*') {
                    $cr = $r.assets | Where-Object name -eq "cudart-llama-bin-win-$variant-x64.zip" | Select-Object -First 1
                    if ($cr) { $plan.cudart_url = $cr.browser_download_url }
                }
                break
            }
        } catch { Write-Log "llama.cpp release lookup failed: $($_.Exception.Message)" }
    }

    # ffmpeg: skip when on PATH or already installed by Monah Server
    $ff = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
    if (-not $ff -and -not (Test-Path (Join-Path $Data 'tools\ffmpeg\ffmpeg.exe'))) {
        $plan.ffmpeg_url = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
    }

    # Visual C++ runtime (llama.cpp and ONNX Runtime need it)
    $vc = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64' -ErrorAction SilentlyContinue
    if (-not $vc -or $vc.Installed -ne 1 -or [int]$vc.Major -lt 14 -or ([int]$vc.Major -eq 14 -and [int]$vc.Minor -lt 40)) {
        $plan.vcredist_url = 'https://aka.ms/vs/17/release/vc_redist.x64.exe'
    }

    $plan.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" } | Set-Content -Path $Out -Encoding ascii
    Write-Log ("plan: " + (($plan.GetEnumerator() | Where-Object { $_.Key -notlike '*_url' } | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ', '))
}

# .NET's ZipFile with the two-argument overload: it exists in every PowerShell (5.1 and 7), and unlike Expand-Archive it
# does not depend on which Microsoft.PowerShell.Archive module PSModulePath happens to load.
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Expand-Zip([string]$zip, [string]$target) {
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $target)
}

function Expand-Into([string]$zip, [string]$dest) {
    $tmp = "$dest.new"
    Expand-Zip $zip $tmp
    return $tmp
}

function Set-ConfigValue([string]$section, [string]$key, [string]$value) {
    # The app creates its config on first start; until then values go into a seed file it reads once.
    $seed = Join-Path $Data 'config\setup-seed.json'
    New-Item -ItemType Directory -Force (Split-Path $seed) | Out-Null
    $o = if (Test-Path $seed) { Get-Content $seed -Raw | ConvertFrom-Json } else { [pscustomobject]@{} }
    if (-not $o.PSObject.Properties[$section]) { $o | Add-Member -NotePropertyName $section -NotePropertyValue ([pscustomobject]@{}) }
    $o.$section | Add-Member -NotePropertyName $key -NotePropertyValue $value -Force
    $o | ConvertTo-Json -Depth 5 | Set-Content $seed -Encoding utf8
}

function Install-Downloads {
    New-Item -ItemType Directory -Force $Data | Out-Null
    $llamaZip = Join-Path $Dir 'llama.zip'
    if (Test-Path $llamaZip) {
        $dest = Join-Path $Data 'llama.cpp'
        Write-Log "installing llama.cpp into $dest"
        $tmp = Expand-Into $llamaZip $dest
        $cudart = Join-Path $Dir 'cudart.zip'
        $exe = Get-ChildItem $tmp -Recurse -Filter llama-server.exe | Select-Object -First 1
        if (-not $exe) { throw 'llama-server.exe is missing from the llama.cpp download' }
        if (Test-Path $cudart) {
            # the CUDA runtime DLLs go next to llama-server.exe
            $ct = "$dest.cudart"
            Expand-Zip $cudart $ct
            Get-ChildItem $ct -Recurse -Filter *.dll | Copy-Item -Destination $exe.DirectoryName -Force
            Remove-Item $ct -Recurse -Force
        }
        if (Test-Path $dest) {
            if (Test-Path "$dest.backup") { Remove-Item "$dest.backup" -Recurse -Force }
            Move-Item $dest "$dest.backup"
        }
        Move-Item $exe.DirectoryName $dest
        if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
        Set-ConfigValue 'server' 'llamaServerPath' (Join-Path $dest 'llama-server.exe')
    }
    $ffZip = Join-Path $Dir 'ffmpeg.zip'
    if (Test-Path $ffZip) {
        $dest = Join-Path $Data 'tools\ffmpeg'
        Write-Log "installing ffmpeg into $dest"
        $tmp = Expand-Into $ffZip $dest
        $bin = Get-ChildItem $tmp -Recurse -Filter ffmpeg.exe | Select-Object -First 1
        if (-not $bin) { throw 'ffmpeg.exe is missing from the ffmpeg download' }
        New-Item -ItemType Directory -Force $dest | Out-Null
        Copy-Item (Join-Path $bin.DirectoryName '*') $dest -Force
        Remove-Item $tmp -Recurse -Force
        Set-ConfigValue 'modelDefaults' 'ffmpegDir' $dest
    }
    Write-Log 'dependencies installed'
}

try {
    if ($Mode -eq 'resolve') { Resolve-Plan } else { Install-Downloads }
    exit 0
} catch {
    Write-Log "ERROR: $($_.Exception.Message)"
    exit 1
}
