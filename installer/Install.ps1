param(
    [switch]$Uninstall,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'WritingToolkit'
$program = Join-Path $root 'Spofix.exe'
$legacyProgram = Join-Path $root 'WritingToolkit.exe'
$extensionFolder = Join-Path $root 'BrowserExtension'
$extensionFiles = @('manifest.json', 'background.js', 'icon.png')
$nativeConfig = Join-Path $root 'native-messaging.json'
$desktopKey = 'HKCU:\Software\Classes\DesktopBackground\Shell\WritingToolkit'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WritingToolkit'
$nativeHostKeys = @(
    'HKCU:\Software\Google\Chrome\NativeMessagingHosts\com.writingtoolkit.desktop',
    'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts\com.writingtoolkit.desktop'
)
$programsFolder = [Environment]::GetFolderPath('Programs')
$startMenuLink = Join-Path $programsFolder 'Spofix.lnk'
$legacyStartMenuLink = Join-Path $programsFolder 'Writing Toolkit.lnk'

function Stop-Spofix {
    $running = @(Get-Process -Name Spofix, WritingToolkit -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -in @($program, $legacyProgram) })
    if ($running.Count -eq 0) { return }
    Start-Process -FilePath $running[0].Path -ArgumentList '--exit' -Wait -WindowStyle Hidden
    foreach ($process in $running) {
        if (!$process.WaitForExit(6000)) { throw 'Close the app from the system tray, then retry.' }
    }
}

if ($Uninstall) {
    Stop-Spofix
    foreach ($key in @($desktopKey, $uninstallKey) + $nativeHostKeys) {
        $relative = $key.Substring('HKCU:\'.Length)
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($relative, $false)
    }
    if (Test-Path -LiteralPath $runKey) {
        Remove-ItemProperty -LiteralPath $runKey -Name WritingToolkit -ErrorAction SilentlyContinue
    }
    $paths = @($startMenuLink, $legacyStartMenuLink, $program, $legacyProgram, $nativeConfig, (Join-Path $root 'Install.ps1'))
    $paths += $extensionFiles | ForEach-Object { Join-Path $extensionFolder $_ }
    foreach ($path in $paths) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
    }
    if ((Test-Path -LiteralPath $extensionFolder) -and
        !(Get-ChildItem -LiteralPath $extensionFolder -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $extensionFolder
    }
    Write-Host 'Spofix uninstalled. Settings remain in LocalAppData\WritingToolkit\Data.'
    return
}

$source = Join-Path $PSScriptRoot 'Spofix.exe'
if (!(Test-Path -LiteralPath $source -PathType Leaf)) {
    throw 'Extract the full installer ZIP before running Install.cmd.'
}
Stop-Spofix
New-Item -Path $root, $extensionFolder -ItemType Directory -Force | Out-Null
Copy-Item -LiteralPath $source -Destination $program -Force
Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $root 'Install.ps1') -Force

foreach ($file in $extensionFiles) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "BrowserExtension\$file") -Destination $extensionFolder -Force
}
@{
    name = 'com.writingtoolkit.desktop'
    description = 'Spofix Windows connection'
    path = $program
    type = 'stdio'
    allowed_origins = @('chrome-extension://heoplapfjmglmjijnfhpjdkpllkibpfn/')
} | ConvertTo-Json | Set-Content -LiteralPath $nativeConfig -Encoding Ascii

foreach ($key in $nativeHostKeys) {
    New-Item -Path $key -Force | Out-Null
    Set-Item -LiteralPath $key -Value $nativeConfig
}
New-Item -Path "$desktopKey\command" -Force | Out-Null
Set-Item -LiteralPath $desktopKey -Value 'Open Spofix'
New-ItemProperty -LiteralPath $desktopKey -Name Icon -Value $program -PropertyType String -Force | Out-Null
Set-Item -LiteralPath "$desktopKey\command" -Value ('"{0}" --desktop' -f $program)

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($startMenuLink)
$shortcut.TargetPath = $program
$shortcut.WorkingDirectory = $root
$shortcut.Save()

New-Item -Path $uninstallKey -Force | Out-Null
$uninstallCommand = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "{0}" -Uninstall' -f (Join-Path $root 'Install.ps1')
$uninstallProperties = @{
    DisplayName = 'Spofix'
    DisplayVersion = '0.1.1'
    DisplayIcon = $program
    InstallLocation = $root
    UninstallString = $uninstallCommand
}
foreach ($value in $uninstallProperties.GetEnumerator()) {
    New-ItemProperty -LiteralPath $uninstallKey -Name $value.Key -Value $value.Value -PropertyType String -Force | Out-Null
}
foreach ($name in @('NoModify', 'NoRepair')) {
    New-ItemProperty -LiteralPath $uninstallKey -Name $name -Value 1 -PropertyType DWord -Force | Out-Null
}

if (Test-Path -LiteralPath $runKey) {
    $run = Get-Item -LiteralPath $runKey
    if ($run.GetValue('WritingToolkit') -eq ('"{0}" --background' -f $legacyProgram)) {
        Set-ItemProperty -LiteralPath $runKey -Name WritingToolkit -Value ('"{0}" --background' -f $program)
    }
}
if ((Test-Path -LiteralPath $legacyStartMenuLink -PathType Leaf) -and
    $shell.CreateShortcut($legacyStartMenuLink).TargetPath -eq $legacyProgram) {
    Remove-Item -LiteralPath $legacyStartMenuLink
}
if (Test-Path -LiteralPath $legacyProgram -PathType Leaf) {
    Remove-Item -LiteralPath $legacyProgram
}
if (!$NoLaunch) { Start-Process -FilePath $program }
Write-Host 'Spofix installed.'
