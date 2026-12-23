<#
Installs the FreeFall Windows app for the current user. No administrator rights needed.
  install.ps1                      download the release that matches this copy, check it, install it
  install.ps1 -From <folder>       install a build you made yourself with build.ps1
  install.ps1 -Uninstall           remove the app and its shortcut (your settings stay unless you add -Everything)
#>
param([string]$Version = '', [string]$From = '', [switch]$Uninstall, [switch]$Everything)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'maxtaylor230911-bot/FreeFall'
$base = Join-Path $env:LOCALAPPDATA 'FreeFall'
$app = Join-Path $base 'app'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'FreeFall.lnk'

function Stop-App {
    $exe = Join-Path $app 'FreeFall.exe'
    if (-not (Test-Path $exe)) { return }
    Start-Process $exe 'quit' -WindowStyle Hidden -Wait
    # Terminals keep a small helper running; it starts again by itself.
    for ($i = 0; $i -lt 30; $i++) {
        $left = Get-Process FreeFall -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
        if (-not $left) { return }
        if ($i -gt 10) { $left | Stop-Process -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Milliseconds 200
    }
}

try {
    if ($Uninstall) {
        Stop-App
        if (Test-Path $link) { Remove-Item $link }
        $what = if ($Everything) { $base } else { $app }
        if (Test-Path $what) { Remove-Item $what -Recurse -Force }
        Write-Output 'FreeFall was removed.'
        exit 0
    }
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'FreeFall needs 64-bit Windows.' }
    $new = Join-Path $base 'app.new'
    if (Test-Path $new) { Remove-Item $new -Recurse -Force }
    New-Item -ItemType Directory -Force $new | Out-Null
    if ($From) { Copy-Item (Join-Path $From '*') $new -Recurse }
    else {
        if (-not $Version) { $Version = (Get-Content (Join-Path $PSScriptRoot '.claude-plugin\plugin.json') -Raw | ConvertFrom-Json).version }
        if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Not a version number: $Version" }
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $url = "https://github.com/$repo/releases/download/v$Version/FreeFall-win-x64.zip"
        $zip = Join-Path $base 'download.zip'
        try {
            Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
            $sum = (Invoke-WebRequest "$url.sha256" -UseBasicParsing).Content
            if ($sum -is [byte[]]) { $sum = [Text.Encoding]::ASCII.GetString($sum) }
            if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $sum.Trim().Split(' ')[0]) { throw 'The download was damaged. Try again.' }
            Expand-Archive $zip $new -Force
        }
        finally { if (Test-Path $zip) { Remove-Item $zip } }
    }
    if (-not (Test-Path (Join-Path $new 'FreeFall.exe'))) { throw 'FreeFall.exe is missing from the package.' }
    Stop-App
    if (Test-Path $app) { Remove-Item $app -Recurse -Force }
    Move-Item $new $app
    $s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    $s.TargetPath = Join-Path $app 'FreeFall.exe'; $s.WorkingDirectory = $app; $s.Description = 'Control your PC by voice or text'; $s.Save()
    Write-Output "FreeFall $((Get-Content (Join-Path $app 'version.txt')).Trim()) is installed."
    exit 0
}
catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
