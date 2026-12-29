# Publishes a self-contained win-x64 build and, if Inno Setup 6 is installed, creates the installer.
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '..\publish\win-x64'
dotnet publish src/Meridian.Desktop/Meridian.Desktop.csproj -c Release -r win-x64 --self-contained true -o $out
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (Test-Path $iscc) { & $iscc (Join-Path $PSScriptRoot '..\installer\Meridian.iss') }
else { Write-Warning "Inno Setup 6 not found; only the publish folder was created: $out" }
