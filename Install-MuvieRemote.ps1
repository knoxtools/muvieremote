$ErrorActionPreference = "Stop"

$installRoot = Join-Path $env:LOCALAPPDATA "MUVIE REMOTE"
$packageRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

$apps = @(
    @{ Name = "Dashboard"; Source = "Dashboard" },
    @{ Name = "Agent"; Source = "Agent" },
    @{ Name = "Server"; Source = "Server" }
)

Add-Type -AssemblyName Microsoft.VisualBasic
$defaultServerUrl = "https://muvie-remote-server-production.up.railway.app"
$serverUrl = [Microsoft.VisualBasic.Interaction]::InputBox(
    "Enter the MUVIE Server URL. For a local-only server, use http://127.0.0.1:5080.",
    "MUVIE REMOTE Server",
    $defaultServerUrl)

if ([string]::IsNullOrWhiteSpace($serverUrl)) {
    $serverUrl = $defaultServerUrl
}
$serverUrl = $serverUrl.TrimEnd('/')
$parsedServerUrl = $null
if (-not [Uri]::TryCreate(
        $serverUrl,
        [UriKind]::Absolute,
        [ref]$parsedServerUrl) -or
    $parsedServerUrl.Scheme -notin @("http", "https")) {
    throw "Enter a valid HTTP or HTTPS MUVIE Server URL."
}

$isLocalServer = $parsedServerUrl.Host -in @("127.0.0.1", "localhost", "::1")
if (-not $isLocalServer -and $parsedServerUrl.Scheme -ne "https") {
    throw "Remote MUVIE Server URLs must use HTTPS. HTTP is allowed only for this PC."
}

$bootstrapKey = [Microsoft.VisualBasic.Interaction]::InputBox(
    "Enter the enrollment key supplied by the MUVIE server administrator. It is required for hosted servers; leave blank only for a new local server.",
    "MUVIE REMOTE Enrollment",
    "")

if ([string]::IsNullOrWhiteSpace($bootstrapKey)) {
    if (-not $isLocalServer) {
        throw "An enrollment key from the MUVIE server administrator is required for a hosted server."
    }

    $bootstrapBytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($bootstrapBytes)
    $rng.Dispose()
    $bootstrapKey = [Convert]::ToBase64String($bootstrapBytes)
}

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
    $deviceId = "MR-" + [Convert]::ToHexString($deviceIdBytes)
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
$agentShortcut.Description = "Start the visible MUVIE Agent. Remote support is opt-in and every session requires approval."
$agentShortcut.Save()

Write-Host ""
Write-Host "MUVIE REMOTE installed successfully." -ForegroundColor Green
Write-Host "Installed to: $installRoot"
Write-Host "The Agent does not auto-start. Use the MUVIE REMOTE Agent shortcut to enable it visibly."
