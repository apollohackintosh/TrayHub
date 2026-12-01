# Installs TrayHub per-user (no admin needed), including everything it depends on.
#   .\Install.ps1            install dependencies, install to %LOCALAPPDATA%\Programs\TrayHub, start with Windows, launch
#   .\Install.ps1 -NoStartup install without the "start with Windows" entry
#   .\Install.ps1 -Uninstall stop, remove files and the startup entry (settings in %APPDATA%\TrayHub are kept)
#
# Dependencies handled automatically:
#   - winget (App Installer) and its frameworks, via Microsoft's Repair-WinGetPackageManager if missing
#   - .NET 8 Desktop Runtime, via winget if missing
#   - If the .NET SDK is present TrayHub is built from this folder; otherwise the latest release is downloaded.
param([switch]$NoStartup, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$repo = 'apollohackintosh/TrayHub'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\TrayHub'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

function Refresh-Path {
    $env:PATH = [Environment]::GetEnvironmentVariable('PATH', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('PATH', 'User')
}

Get-Process TrayHub -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if ($Uninstall) {
    Remove-ItemProperty -Path $run -Name TrayHub -ErrorAction SilentlyContinue
    Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'TrayHub.lnk') -ErrorAction SilentlyContinue
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    Write-Host "TrayHub removed. Settings remain in $env:APPDATA\TrayHub."
    return
}

# 1. winget
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Write-Host 'Installing winget (App Installer) and its dependencies...'
    try { Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe -ErrorAction Stop } catch { }
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope CurrentUser | Out-Null
        Install-Module Microsoft.WinGet.Client -Scope CurrentUser -Force -AllowClobber -Repository PSGallery
        Repair-WinGetPackageManager -Latest -Force
    }
    Refresh-Path
}

# 2. .NET 8 Desktop Runtime
$hasRuntime = $false
try { $hasRuntime = [bool](& dotnet --list-runtimes 2>$null | Select-String '^Microsoft\.WindowsDesktop\.App 8\.') } catch { }
if (-not $hasRuntime) {
    Write-Host 'Installing .NET 8 Desktop Runtime...'
    winget install --id Microsoft.DotNet.DesktopRuntime.8 --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity
    Refresh-Path
}

# 3. TrayHub itself
$hasSdk = $false
try { $hasSdk = [bool](& dotnet --list-sdks 2>$null | Select-String '^(8|9|10)\.') } catch { }
$project = Join-Path $PSScriptRoot 'TrayHub.csproj'
if ($hasSdk -and (Test-Path $project)) {
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $dest -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
} else {
    Write-Host 'Downloading the latest TrayHub release...'
    $rel = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers @{ 'User-Agent' = 'TrayHub-installer' }
    $asset = $rel.assets | Where-Object name -like 'TrayHub-*-win-x64.zip' | Select-Object -First 1
    if (-not $asset) { throw 'No release package found.' }
    $zip = Join-Path $env:TEMP $asset.name
    Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
    New-Item -ItemType Directory -Force $dest | Out-Null
    Expand-Archive $zip -DestinationPath $dest -Force
    Remove-Item $zip
}
$exe = Join-Path $dest 'TrayHub.exe'

if (-not $NoStartup) { Set-ItemProperty -Path $run -Name TrayHub -Value "`"$exe`"" }

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'TrayHub.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = $exe; $s.Arguments = '--show'; $s.Description = 'Updates and utilities hub'; $s.Save()

Start-Process $exe
Write-Host "TrayHub installed to $dest and running in the tray."
