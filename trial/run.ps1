$env:GALLIUM_DRIVER = "llvmpipe"
New-Item -ItemType Directory -Force "$env:APPDATA/CutSight" | Out-Null
'{"AllowTools": true, "FindUpdates": false}' | Set-Content "$env:APPDATA/CutSight/viewer.json"
dotnet build trial/map.cs -c Release -o out/map | Select-Object -Last 2
$map = "out/map/map.exe"
function One($exe, $tag, [string[]]$more) { Remove-Item "$env:APPDATA/CutSight/programs.json" -ErrorAction Ignore; & $map $exe $tag @more 2>&1 }
One out/floor/Floor.exe "floor: console" @("console")
One out/floor/Floor.exe "floor: window, software" @("soft")
One out/floor/Floor.exe "floor: window, OpenGL" @()
One out/cs/CutSight.exe "now" @("play")
$env:DOTNET_TieredPGO = "0"; One out/cs/CutSight.exe "no PGO" @("play"); $env:DOTNET_TieredPGO = $null
$env:DOTNET_gcConcurrent = "0"; One out/cs/CutSight.exe "GC not concurrent" @(); $env:DOTNET_gcConcurrent = $null
$env:DOTNET_EnableWriteXorExecute = "0"; One out/cs/CutSight.exe "no W^X" @("play"); $env:DOTNET_EnableWriteXorExecute = $null
$env:TRIAL_SKIA = "8"; One out/cs/CutSight.exe "Skia 8 MB" @("play"); $env:TRIAL_SKIA = $null
$env:TRIAL_SOFT = "1"; One out/cs/CutSight.exe "without OpenGL" @(); $env:TRIAL_SOFT = $null
$env:TRIAL_THROW = "1"; One out/cs/CutSight.exe "exceptions" @("play")
Get-Content "$env:TEMP/throws.txt" -ErrorAction Ignore | Select-Object -First 80
exit 0
