<# Builds FreeFall into dist\, ready for install.ps1 -From dist\app. Add -Zip for the release package. Needs the .NET 10 SDK. #>
param([switch]$Zip)
$ErrorActionPreference = 'Stop'
$dotnet = if (Test-Path "$env:USERPROFILE\.dotnet-sdk\dotnet.exe") { "$env:USERPROFILE\.dotnet-sdk\dotnet.exe" } else { 'dotnet' }
$version = (Get-Content "$PSScriptRoot\.claude-plugin\plugin.json" -Raw | ConvertFrom-Json).version
$out = "$PSScriptRoot\dist\app"
if (Test-Path "$PSScriptRoot\dist") { Remove-Item "$PSScriptRoot\dist" -Recurse -Force }
& $dotnet publish "$PSScriptRoot\app\FreeFall.csproj" -c Release -r win-x64 --self-contained -p:Version=$version -p:DebugType=none -p:SatelliteResourceLanguages=en -o $out --nologo -v q
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Set-Content "$out\version.txt" $version -Encoding ascii
Copy-Item "$PSScriptRoot\LICENSE" $out -ErrorAction SilentlyContinue
if ($Zip) {
    $file = "$PSScriptRoot\dist\FreeFall-win-x64.zip"
    Compress-Archive "$out\*" $file
    Set-Content "$file.sha256" "$((Get-FileHash $file -Algorithm SHA256).Hash.ToLower())  FreeFall-win-x64.zip" -Encoding ascii
}
Write-Output "Built FreeFall $version"
