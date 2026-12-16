$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path

$serverUrlFile = Join-Path $root "server.url.txt"
$bootstrapKeyFile = Join-Path $root "bootstrap.key.txt"
$serverUrl = if (Test-Path $serverUrlFile) {
    (Get-Content $serverUrlFile -Raw).Trim()
} else {
    "http://127.0.0.1:5080"
}
$bootstrapKey = if (Test-Path $bootstrapKeyFile) {
    (Get-Content $bootstrapKeyFile -Raw).Trim()
} else {
    throw "MUVIE REMOTE bootstrap key is missing."
}

$env:Muvie__BootstrapKey = $bootstrapKey
$env:MuvieAgent__BootstrapKey = $bootstrapKey
$env:Muvie__ServerUrl = $serverUrl
$env:MuvieAgent__ServerUrl = $serverUrl
$env:MUVIE_SERVER_URL = $serverUrl
$env:MuvieAgent__DeviceId = "PC-" + [Environment]::MachineName
$env:MuvieAgent__DeviceName = [Environment]::MachineName
$env:MuvieAgent__UnattendedAccess = "false"

$uri = [Uri]$serverUrl
$isLocalServer = $uri.Host -in @("127.0.0.1","localhost","::1")
if ($isLocalServer) {
    Start-Process -FilePath (Join-Path $root "Server\MuvieRemote.Server.exe") `
        -ArgumentList "--urls http://0.0.0.0:5080" `
        -WorkingDirectory (Join-Path $root "Server") `
        -WindowStyle Hidden

    Start-Sleep -Seconds 3
}

Start-Process -FilePath (Join-Path $root "Agent\MuvieRemote.Agent.exe") `
    -WorkingDirectory (Join-Path $root "Agent") `
    -WindowStyle Hidden
