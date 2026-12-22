$ErrorActionPreference = "Stop"

$installRoot = Join-Path $env:LOCALAPPDATA "MUVIE REMOTE"
$packageRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

$apps = @(
    @{ Name = "Dashboard"; Source = "Dashboard" },
    @{ Name = "Agent"; Source = "Agent" },
    @{ Name = "Server"; Source = "Server" },
    @{ Name = "BrowserExtension"; Source = "BrowserExtension" }
)

$serverUrl = "https://muvie-remote-server-production.up.railway.app"
$bootstrapKey = ""

New-Item -ItemType Directory -Force -Path $installRoot | Out-Null

foreach ($app in $apps) {
    $source = Join-Path $packageRoot $app.Source
    $destination = Join-Path $installRoot $app.Name
    if (-not (Test-Path $source)) {
        throw "Missing package: $source"
    }
    Copy-Item -Recurse -Force $source $destination
}

$desktop = [Environment]::GetFolderPath("Desktop")
$startMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
New-Item -ItemType Directory -Force -Path $startMenu | Out-Null

$dashboardExe = Join-Path $installRoot "Dashboard\MuvieRemote.Console.exe"
$shell = New-Object -ComObject WScript.Shell

foreach ($path in @(
    (Join-Path $desktop "MUVIE REMOTE.lnk"),
    (Join-Path $startMenu "MUVIE REMOTE.lnk")
)) {
    $shortcut = $shell.CreateShortcut($path)
    $shortcut.TargetPath = $dashboardExe
    $shortcut.WorkingDirectory = Join-Path $installRoot "Dashboard"
    $shortcut.Description = "Open MUVIE REMOTE"
    $shortcut.Save()
}

$startLauncher = Join-Path $installRoot "Start-MuvieRemote.ps1"
Copy-Item -Force (Join-Path $packageRoot "Start-MuvieRemote.ps1") $startLauncher

Set-Content -Path (Join-Path $installRoot "server.url.txt") -Value $serverUrl -NoNewline
Set-Content -Path (Join-Path $installRoot "bootstrap.key.txt") -Value $bootstrapKey -NoNewline

$identityFolder = Join-Path $env:LOCALAPPDATA "MuvieRemote"
$deviceIdPath = Join-Path $identityFolder "device.id"
New-Item -ItemType Directory -Force -Path $identityFolder | Out-Null
if (-not (Test-Path $deviceIdPath)) {
    $deviceIdBytes = New-Object byte[] 12
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($deviceIdBytes)
    $rng.Dispose()
    $deviceId = "MR-" + [BitConverter]::ToString($deviceIdBytes).Replace("-", "")
    Set-Content -Path $deviceIdPath -Value $deviceId -NoNewline
}

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name "MUVIE REMOTE" -ErrorAction SilentlyContinue
}

$agentShortcutPath = Join-Path $startMenu "MUVIE REMOTE Agent.lnk"
$agentShortcut = $shell.CreateShortcut($agentShortcutPath)
$agentShortcut.TargetPath = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
$agentShortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$startLauncher`""
$agentShortcut.WorkingDirectory = $installRoot
$agentShortcut.Description = "Start the visible MUVIE Agent. The Dashboard starts it automatically; remote support requires local consent and every session requires approval."
$agentShortcut.Save()

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
$powerShellPath = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
$agentCommand = "`"$powerShellPath`" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$startLauncher`""
Set-ItemProperty -Path $runKey -Name "MUVIE REMOTE Agent" -Value $agentCommand

Write-Host ""
Write-Host "MUVIE REMOTE installed successfully." -ForegroundColor Green
Write-Host "Installed to: $installRoot"
Write-Host "The visible Agent starts at Windows sign-in. Local consent and approval for every remote session are still required."
