# Puts Inno Setup into a temporary folder, at a fixed version checked against its SHA-256, and gives the path of its compiler.
$ErrorActionPreference = 'Stop'
$sha = "9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732"
$folder = Join-Path ([IO.Path]::GetTempPath()) "innosetup-6.7.3"
if (-not (Test-Path "$folder\ISCC.exe")) {
  $file = "$folder.exe"
  Invoke-WebRequest "https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe" -OutFile $file
  if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $sha) { throw "SHA-256 of innosetup-6.7.3.exe does not match" }
  Start-Process $file -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/PORTABLE=1', "/DIR=$folder" -Wait
}
"$folder\ISCC.exe"
