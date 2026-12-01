# Builds TrayHub and installs it per-user (no admin needed).
#   .\Install.ps1            build, install to %LOCALAPPDATA%\Programs\TrayHub, start with Windows, launch
#   .\Install.ps1 -NoStartup install without the "start with Windows" entry
#   .\Install.ps1 -Uninstall stop, remove files and the startup entry (settings in %APPDATA%\TrayHub are kept)
param([switch]$NoStartup, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\TrayHub'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

Get-Process TrayHub -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if ($Uninstall) {
    Remove-ItemProperty -Path $run -Name TrayHub -ErrorAction SilentlyContinue
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    Write-Host "TrayHub removed. Settings remain in $env:APPDATA\TrayHub."
    return
}

dotnet publish "$PSScriptRoot\TrayHub.csproj" -c Release -r win-x64 --self-contained false -o $dest -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
$exe = Join-Path $dest 'TrayHub.exe'

if (-not $NoStartup) { Set-ItemProperty -Path $run -Name TrayHub -Value "`"$exe`"" }

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'TrayHub.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = $exe; $s.Arguments = '--show'; $s.Description = 'Updates and utilities hub'; $s.Save()

Start-Process $exe
Write-Host "TrayHub installed to $dest and running in the tray."
