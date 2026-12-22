$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$outputRoot = Join-Path $root "dist"
if (Test-Path $outputRoot) {
    Remove-Item -LiteralPath $outputRoot -Recurse -Force
}

$sharedFiles = @(
    "background.js",
    "content.js",
    "sidebar.css",
    "sidebar.html",
    "sidebar.js"
)

foreach ($browser in @("chrome", "firefox")) {
    $packageRoot = Join-Path $outputRoot $browser
    New-Item -ItemType Directory -Force -Path $packageRoot | Out-Null
    Copy-Item -LiteralPath (Join-Path (Join-Path $root $browser) "manifest.json") `
        -Destination (Join-Path $packageRoot "manifest.json")
    foreach ($file in $sharedFiles) {
        Copy-Item -LiteralPath (Join-Path $root $file) `
            -Destination (Join-Path $packageRoot $file)
    }

    $iconRoot = Join-Path $packageRoot "icons"
    New-Item -ItemType Directory -Force -Path $iconRoot | Out-Null
    foreach ($size in @(16, 48, 128)) {
        Copy-Item -LiteralPath (Join-Path (Join-Path $root "icons") "icon$size.png") `
            -Destination (Join-Path $iconRoot "icon$size.png")
    }

    $archiveName = "MUVIE-REMOTE-{0}-extension.zip" -f $browser
    $archive = Join-Path $outputRoot $archiveName
    Compress-Archive -Path (Join-Path $packageRoot "*") `
        -DestinationPath $archive -CompressionLevel Optimal
}

Write-Host "Built Chrome/Edge and Firefox extension packages in $outputRoot"
