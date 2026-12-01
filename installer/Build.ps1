param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root "dist\$Runtime"
$extension = Join-Path $output 'BrowserExtension'
$archive = Join-Path $root "dist\WritingToolkit-$Runtime.zip"

$publishFlags = @(
    '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $output, '--nologo'
)
dotnet publish (Join-Path $root 'WritingToolkit.csproj') @publishFlags
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -Path $extension -ItemType Directory -Force | Out-Null
foreach ($file in @('manifest.json', 'background.js', 'icon.png')) {
    Copy-Item -LiteralPath (Join-Path $root "browser-extension\$file") -Destination $extension -Force
}
foreach ($file in @('Install.cmd', 'Install.ps1', 'Uninstall.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $output -Force
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $output -Force
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $archive -CompressionLevel Optimal -Force
Write-Host $archive
