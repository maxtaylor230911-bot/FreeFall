# Builds and runs every test. Nothing appears on your screen: tests that need windows use a hidden desktop.
param([string]$Filter = '', [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$dotnet = if (Test-Path "$env:USERPROFILE\.dotnet-sdk\dotnet.exe") { "$env:USERPROFILE\.dotnet-sdk\dotnet.exe" } else { 'dotnet' }
if (-not $NoBuild) { & $dotnet build "$PSScriptRoot\tests\FreeFall.Tests.csproj" -c Debug --nologo -v q; if ($LASTEXITCODE) { exit $LASTEXITCODE } }
$exe = Get-ChildItem "$PSScriptRoot\tests\bin\Debug" -Recurse -Filter FreeFall.Tests.exe | Select-Object -First 1
$out = Join-Path $env:TEMP "freefall-tests-$PID.txt"
& "$PSScriptRoot\tests\hidden.ps1" -Exe $exe.FullName -Arguments $(if ($Filter) { "-class $Filter" } else { '' }) -Out $out -Seconds 75
exit $LASTEXITCODE
