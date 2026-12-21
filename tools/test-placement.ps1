#requires -Version 7.6
# Run after tools/build.ps1. No live apps, models, GPU hardware or credentials required.
$ErrorActionPreference = 'Stop'
$dll = Get-Item "$PSScriptRoot/../src/MonahServer/bin/x64/Release/net10.0-windows*/win-x64/MonahServer.dll"
$assembly = [Reflection.Assembly]::LoadFrom($dll.FullName)
$placement = $assembly.GetType('MonahServer.Services.GpuPlacement', $true)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$apply = $placement.GetMethod('Apply', $flags)
$parse = $placement.GetMethod('Parse', $flags)
$comfy = $assembly.GetType('MonahServer.Services.Comfy.ComfyGpu', $true).GetMethod('Choose', $flags)
$script:passed = 0

function Test-Placement([string]$Inventory, [double]$Need, [string]$Expected, [hashtable]$Options = @{}, [string]$Targets = '') {
    $devices = $parse.Invoke($null, @($Inventory))
    $model = [MonahServer.Services.ModelPreset]::new()
    $globalOptions = [MonahServer.Services.ModelPreset]::new()
    foreach ($item in $Options.GetEnumerator()) { $globalOptions.Set($item.Key, $item.Value) }
    $estimate = [Func[MonahServer.Services.ModelPreset, MonahServer.Services.ModelPreset, Nullable[double]]]{ $Need }
    $changed = $apply.Invoke($null, @($model, $globalOptions, $devices, 512, $estimate))
    if ($changed -ne ($Expected.Length -gt 0) -or [string]$model.Get('device') -cne $Expected) {
        throw "Wrong device selection for $Inventory ($Need MiB), expected '$Expected'"
    }
    if ($Targets -and $model.Get('fit-target') -ne $Targets) { throw 'Device reserve order changed' }
    if ($Expected.Contains(',') -and $model.Get('split-mode') -ne 'layer') { throw 'Expected layer splitting' }
    if (!$changed -and $model.Values.Count) { throw 'Fallback changed the preset' }
    $script:passed++
}

$one = 'CUDA0: GPU A (24576 MiB, 23200 MiB free)'
$two = "$one`nCUDA1: GPU B (10240 MiB, 9000 MiB free)"
Test-Placement '' 1000 ''
Test-Placement 'CPU0: CPU (12345 MiB, 12000 MiB free)' 1000 ''
Test-Placement 'invalid' 1000 ''
Test-Placement $one 6000 ''
Test-Placement $two 21800 'CUDA0'
Test-Placement $two 28000 'CUDA0,CUDA1'
Test-Placement $two 32000 ''
Test-Placement $two 0 ''
Test-Placement $two 4000 '' @{'fit-target'='1,2,3'}
Test-Placement $two 4000 '' @{fit='off'}
foreach ($key in 'device','dev','ts','sm','ngl','ot','mg','cpu-moe','model-draft') {
    Test-Placement $two 4000 '' @{$key='manual'}
}
Test-Placement "$two`nCUDA2: GPU C (16384 MiB, 15000 MiB free)" 30000 'CUDA0,CUDA2' @{'fit-target'='1024,768,1234'} '1024,1234'
Test-Placement "$two`nCUDA2: GPU C (16384 MiB, 15000 MiB free)" 40000 'CUDA0,CUDA2,CUDA1'
Test-Placement ($two.Replace('23200','512')) 4000 'CUDA1' @{fitt='1024,768'} '768'
Test-Placement ($two.Replace('CUDA','Vulkan')) 28000 'Vulkan0,Vulkan1'
Test-Placement ($two.Replace('CUDA','ROCm')) 4000 'ROCm0'
Test-Placement ($two.Replace('CUDA','SYCL')) 4000 'SYCL0'
Test-Placement ($two.Replace('CUDA1','Vulkan0')) 28000 ''
$id1 = 'GPU-' + [guid]::NewGuid()
$id2 = 'GPU-' + [guid]::NewGuid()
$sample = "$id1, 21000, 90, Disabled`n$id2, 9000, 0, [N/A]"
foreach ($case in @(@(8000,$id2),@(15000,$id1),@(25000,$null))) {
    if ($comfy.Invoke($null, @($sample,[double]$case[0])) -ne $case[1]) { throw 'Wrong ComfyUI selection' }
    $script:passed++
}
"$script:passed placement checks passed"
