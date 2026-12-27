$env:GALLIUM_DRIVER = "llvmpipe"
dotnet tool install -g dotnet-stack | Out-Null
$env:PATH += ";$env:USERPROFILE/.dotnet/tools"
New-Item -ItemType Directory -Force "$env:APPDATA/CutSight" | Out-Null
'{"AllowTools": true, "FindUpdates": false, "ShowStock": true, "StockCells": 1200}' | Set-Content "$env:APPDATA/CutSight/viewer.json"
dotnet build trial/map.cs -c Release -o out/map | Select-Object -Last 2
$map = "out/map/map.exe"
function One($exe, $tag, [string[]]$more) { Remove-Item "$env:APPDATA/CutSight/programs.json" -ErrorAction Ignore; & $map $exe $tag @more 2>&1 }
$env:TRIAL_THROW = "1"; One out/cs/CutSight.exe "exceptions" @("play"); $env:TRIAL_THROW = $null
Get-Content "$env:TEMP/throws.txt" -ErrorAction Ignore | Select-Object -First 120
$env:TRIAL_SOFT = "1"; One out/cs/CutSight.exe "without OpenGL" @(); $env:TRIAL_SOFT = $null
One out/cs/CutSight.exe "now" @("play")
$env:DOTNET_GCgen0size = "400000"; One out/cs/CutSight.exe "gen0 4 MB" @("play"); $env:DOTNET_GCgen0size = $null
$env:TRIAL_SKIA = "8"; One out/cs/CutSight.exe "Skia 8 MB" @("play"); $env:TRIAL_SKIA = $null
$env:DOTNET_TieredCompilation = "0"; One out/cs/CutSight.exe "not tiered" @("play"); $env:DOTNET_TieredCompilation = $null
$env:DOTNET_TieredPGO = "0"; One out/cs/CutSight.exe "no PGO" @("play"); $env:DOTNET_TieredPGO = $null
exit 0
