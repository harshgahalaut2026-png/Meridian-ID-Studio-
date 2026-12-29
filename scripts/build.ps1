# Restore, build and test the solution. Run from the repository root on Windows with the .NET 8 SDK.
$ErrorActionPreference = 'Stop'
dotnet --version
dotnet restore Meridian.sln
dotnet build Meridian.sln -c Release --no-restore
dotnet test tests/Meridian.Tests/Meridian.Tests.csproj -c Release --no-build --logger "trx;LogFileName=results.trx"
Write-Host "Build and tests finished. Paste any errors into the next Claude session." -ForegroundColor Green
