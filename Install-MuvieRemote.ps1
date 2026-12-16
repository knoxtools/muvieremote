$ErrorActionPreference = "Stop"

$installRoot = Join-Path $env:LOCALAPPDATA "MUVIE REMOTE"
$packageRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

$apps = @(
    @{ Name = "Dashboard"; Source = "Dashboard" },
    @{ Name = "Agent"; Source = "Agent" },
    @{ Name = "Server"; Source = "Server" }
)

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

Add-Type -AssemblyName Microsoft.VisualBasic
$serverUrl = [Microsoft.VisualBasic.Interaction]::InputBox(
    "Enter the MUVIE Server URL. For this PC as the server, use http://127.0.0.1:5080",
    "MUVIE REMOTE Server",
    "http://127.0.0.1:5080")

if ([string]::IsNullOrWhiteSpace($serverUrl)) {
    $serverUrl = "http://127.0.0.1:5080"
}
$serverUrl = $serverUrl.TrimEnd('/')

$bootstrapKey = [Microsoft.VisualBasic.Interaction]::InputBox(
    "Enter the shared enrollment bootstrap key. Leave blank to generate a new key for this server.",
    "MUVIE REMOTE Enrollment",
    "")

if ([string]::IsNullOrWhiteSpace($bootstrapKey)) {
    $bootstrapBytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bootstrapBytes)
    $rng.Dispose()
    $bootstrapKey = [Convert]::ToBase64String($bootstrapBytes)
}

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
    $deviceId = "MR-" + [Convert]::ToHexString($deviceIdBytes)
    Set-Content -Path $deviceIdPath -Value $deviceId -NoNewline
}

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
$agentCommand = "powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$startLauncher`""
Set-ItemProperty -Path $runKey -Name "MUVIE REMOTE" -Value $agentCommand

Start-Process -FilePath "powershell.exe" `
    -ArgumentList @(
        "-NoProfile",
        "-ExecutionPolicy",
        "Bypass",
        "-WindowStyle",
        "Hidden",
        "-File",
        "`"$startLauncher`""
    ) `
    -WindowStyle Hidden

Write-Host ""
Write-Host "MUVIE REMOTE installed successfully." -ForegroundColor Green
Write-Host "Installed to: $installRoot"
