param(
    [switch]$ServerOnly
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path

$serverUrlFile = Join-Path $root "server.url.txt"
$bootstrapKeyFile = Join-Path $root "bootstrap.key.txt"
$serverUrl = if (Test-Path $serverUrlFile) {
    [System.IO.File]::ReadAllText($serverUrlFile).Trim()
} else {
    "https://muvie-remote-server-production.up.railway.app"
}
$bootstrapKey = if (Test-Path $bootstrapKeyFile) {
    [System.IO.File]::ReadAllText($bootstrapKeyFile).Trim()
} else {
    ""
}
$adminSetupCodeFile = Join-Path $root "admin-setup-code.txt"
$adminSetupCode = if (Test-Path $adminSetupCodeFile) {
    [System.IO.File]::ReadAllText($adminSetupCodeFile).Trim()
} else {
    $env:Muvie__AdminSetupCode
}

$env:Muvie__BootstrapKey = $bootstrapKey
$env:Muvie__AdminSetupCode = $adminSetupCode
$env:MuvieAgent__BootstrapKey = $bootstrapKey
$env:Muvie__ServerUrl = $serverUrl
$env:MuvieAgent__ServerUrl = $serverUrl
$env:MUVIE_SERVER_URL = $serverUrl
$deviceIdPath = Join-Path $env:LOCALAPPDATA "MuvieRemote\device.id"
if (-not (Test-Path $deviceIdPath)) {
    $identityFolder = Split-Path -Parent $deviceIdPath
    New-Item -ItemType Directory -Force -Path $identityFolder | Out-Null
    $deviceIdBytes = New-Object byte[] 12
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng.GetBytes($deviceIdBytes)
    $rng.Dispose()
    $deviceId = "MR-" + [BitConverter]::ToString($deviceIdBytes).Replace("-", "")
    Set-Content -Path $deviceIdPath -Value $deviceId -NoNewline
}
$env:MuvieAgent__DeviceId = [System.IO.File]::ReadAllText($deviceIdPath).Trim()
$env:MuvieAgent__DeviceName = [Environment]::MachineName
$env:MuvieAgent__UnattendedAccess = "false"

$uri = [Uri]$serverUrl
$isLocalServer = $uri.Host -in @("127.0.0.1","localhost","::1")
if ($isLocalServer) {
    $serverProcess = Get-Process -Name "MuvieRemote.Server" -ErrorAction SilentlyContinue
    if (-not $serverProcess) {
        Start-Process -FilePath (Join-Path $root "Server\MuvieRemote.Server.exe") `
            -ArgumentList "--urls http://127.0.0.1:5080" `
            -WorkingDirectory (Join-Path $root "Server") `
            -WindowStyle Normal
    }

    Start-Sleep -Seconds 3
}

if ($ServerOnly) {
    return
}

$agentProcess = Get-Process -Name "MuvieRemote.Agent" -ErrorAction SilentlyContinue
if (-not $agentProcess) {
    Start-Process -FilePath (Join-Path $root "Agent\MuvieRemote.Agent.exe") `
        -WorkingDirectory (Join-Path $root "Agent") `
        -WindowStyle Normal
}
