$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

Remove-Item -Recurse -Force (Join-Path $root "publish") -ErrorAction SilentlyContinue
Remove-Item -Force (Join-Path $root "MUVIE-REMOTE-Setup.exe") -ErrorAction SilentlyContinue

dotnet publish ".\MuvieRemote.Console\MuvieRemote.Console.csproj" `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output ".\publish\Dashboard"

dotnet publish ".\MuvieRemote.Agent\MuvieRemote.Agent.csproj" `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output ".\publish\Agent"

dotnet publish ".\MuvieRemote.Server\MuvieRemote.Server.csproj" `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output ".\publish\Server"

& (Join-Path $root "BrowserExtension\Build-BrowserExtension.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "Could not build the browser extensions."
}
New-Item -ItemType Directory -Force -Path ".\publish\BrowserExtension" | Out-Null
Copy-Item -Recurse -Force ".\BrowserExtension\dist\*" ".\publish\BrowserExtension"
Copy-Item ".\BrowserExtension\README.md" ".\publish\BrowserExtension\README.md"

Copy-Item ".\Install-MuvieRemote.ps1" ".\publish\Install-MuvieRemote.ps1"
Copy-Item ".\Start-Published-MuvieRemote.ps1" ".\publish\Start-MuvieRemote.ps1"

$sedPath = Join-Path $root "MUVIE-REMOTE-Setup.sed"
$targetExe = Join-Path $root "MUVIE-REMOTE-Setup.exe"
$packageDirectory = Join-Path $root "publish"
Remove-Item -Force $sedPath -ErrorAction SilentlyContinue

@"
@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0Install-MuvieRemote.ps1"
"@ | Set-Content -Encoding ASCII (Join-Path $packageDirectory "Install.cmd")

$configPath = Join-Path $root "MUVIE-REMOTE-Setup-config.txt"
$archivePath = Join-Path $root "MUVIE-REMOTE-Package.7z"
$sevenZip = Join-Path $root "7z-full\7z.sfx"
$sevenZa = Join-Path $root "7z-extra\x64\7za.exe"

@'
;!@Install@!UTF-8!
Title="MUVIE REMOTE"
BeginPrompt="Install MUVIE REMOTE on this PC?"
RunProgram="hidcon:Install.cmd"
Directory="MUVIE REMOTE"
OverwriteMode="1"
;!@InstallEnd@!
'@ | Set-Content -Encoding UTF8 $configPath

Remove-Item -Force $archivePath -ErrorAction SilentlyContinue
& $sevenZa a -t7z -m0=lzma2 -mx=5 $archivePath (Join-Path $packageDirectory "*")
if ($LASTEXITCODE -ne 0) {
    throw "Could not create the 7-Zip package."
}

$output = [System.IO.File]::Create($targetExe)
foreach ($source in @($sevenZip, $configPath, $archivePath)) {
    $input = [System.IO.File]::OpenRead($source)
    $input.CopyTo($output)
    $input.Dispose()
}
$output.Dispose()

if (-not (Test-Path $targetExe)) {
    throw "Could not create MUVIE-REMOTE-Setup.exe"
}

Write-Host ""
Write-Host "Single application installer created:" -ForegroundColor Green
Write-Host $targetExe
