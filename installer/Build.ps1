param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root "dist\Spofix-$Runtime"
$extension = Join-Path $output 'BrowserExtension'
$archive = Join-Path $root "dist\Spofix-$Runtime.zip"

$publishFlags = @(
    '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $output, '--nologo'
)
dotnet publish (Join-Path $root 'Spofix.csproj') @publishFlags
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -Path $extension -ItemType Directory -Force | Out-Null
# Spofix 0.1.4 through 0.1.9 require these entries to update directly to the latest release.
Set-Content -LiteralPath (Join-Path $extension 'manifest.json') -Value '{}' -Encoding Ascii
Set-Content -LiteralPath (Join-Path $extension 'background.js') -Value '// Removed browser integration.' -Encoding Ascii
Set-Content -LiteralPath (Join-Path $extension 'icon.png') -Value 'Legacy updater compatibility.' -Encoding Ascii
foreach ($file in @('Install.cmd', 'Install.ps1', 'Uninstall.cmd')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $output -Force
}
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $output -Force
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $archive -CompressionLevel Optimal -Force
Write-Host $archive
