param(
    [switch]$Uninstall,
    [switch]$NoLaunch,
    [switch]$Update,
    [string]$PackageRoot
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

function Uninstall-Spofix {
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
}

function Register-Spofix([string]$Version) {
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
        DisplayVersion = $Version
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
        Remove-Item -LiteralPath $legacyStartMenuLink -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $legacyProgram -PathType Leaf) {
        Remove-Item -LiteralPath $legacyProgram -ErrorAction SilentlyContinue
    }
}

function Install-Spofix([string]$SourceRoot) {
    $source = Join-Path $SourceRoot 'Spofix.exe'
    $installer = Join-Path $SourceRoot 'Install.ps1'
    foreach ($file in @($source, $installer) + @($extensionFiles | ForEach-Object { Join-Path $SourceRoot "BrowserExtension\$_" })) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
            throw 'The Spofix package is incomplete. Extract the full installer ZIP.'
        }
    }
    $version = [version](Get-Item -LiteralPath $source).VersionInfo.FileVersion
    $hasPrevious = Test-Path -LiteralPath $program -PathType Leaf
    $previousVersion = $null
    if ($hasPrevious) {
        [version]::TryParse((Get-Item -LiteralPath $program).VersionInfo.FileVersion, [ref]$previousVersion) | Out-Null
    }
    if ($Update -and $previousVersion -and $version -le $previousVersion) {
        Write-Host 'The installed Spofix version is already as new as this update.'
        return
    }

    New-Item -Path $root, $extensionFolder -ItemType Directory -Force | Out-Null
    $suffix = [Guid]::NewGuid().ToString('N')
    $replacement = Join-Path $root "Spofix.installing-$suffix.exe"
    $backup = Join-Path $root "Spofix.previous-$suffix.exe"
    $swapped = $false
    try {
        Copy-Item -LiteralPath $source -Destination $replacement
        Stop-Spofix
        if ($hasPrevious) {
            [IO.File]::Replace($replacement, $program, $backup)
        } else {
            [IO.File]::Move($replacement, $program)
        }
        $swapped = $true

        Copy-Item -LiteralPath $installer -Destination (Join-Path $root 'Install.ps1') -Force
        foreach ($file in $extensionFiles) {
            Copy-Item -LiteralPath (Join-Path $SourceRoot "BrowserExtension\$file") -Destination $extensionFolder -Force
        }
        Register-Spofix $version.ToString(3)
        Remove-Item -LiteralPath $backup -ErrorAction SilentlyContinue
    } catch {
        if ($swapped) {
            if ($hasPrevious) {
                [IO.File]::Replace($backup, $program, [NullString]::Value)
                if ($previousVersion) {
                    Set-ItemProperty -LiteralPath $uninstallKey -Name DisplayVersion -Value $previousVersion.ToString(3) -ErrorAction SilentlyContinue
                }
            } else {
                Remove-Item -LiteralPath $program -ErrorAction SilentlyContinue
            }
        }
        throw
    } finally {
        Remove-Item -LiteralPath $replacement -ErrorAction SilentlyContinue
    }
}

function Remove-UpdateStage([string]$Folder) {
    $files = @('Spofix.exe', 'Install.ps1', 'package.zip') + @($extensionFiles | ForEach-Object { "BrowserExtension\$_" })
    foreach ($file in $files) {
        Remove-Item -LiteralPath (Join-Path $Folder $file) -ErrorAction SilentlyContinue
    }
    $extension = Join-Path $Folder 'BrowserExtension'
    foreach ($path in @($extension, $Folder)) {
        if ((Test-Path -LiteralPath $path -PathType Container) -and
            !(Get-ChildItem -LiteralPath $path -Force | Select-Object -First 1)) {
            Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
        }
    }
}

$sourceRoot = $PSScriptRoot
$cleanStage = $false
$mutex = [Threading.Mutex]::new($false, ('Local\Spofix-installer-' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value))
$locked = $false
$errorFile = Join-Path $root 'Data\last-update-error.txt'
try {
    try { $locked = $mutex.WaitOne(20000) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another Spofix installation is running. Try again.' }
    if ($Update) {
        if ($Uninstall -or !$PackageRoot) { throw 'An update package folder is required.' }
        $stage = Get-Item -LiteralPath $PackageRoot
        $tempPath = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd([IO.Path]::DirectorySeparatorChar)
        if (!$stage.PSIsContainer -or $stage.Parent.FullName -ne $tempPath -or $stage.Name -notlike 'Spofix-update-*' -or
            ($stage.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The update package is outside the temporary update folder.'
        }
        $sourceRoot = $stage.FullName
        $cleanStage = $true
    }
    if ($Uninstall) {
        Uninstall-Spofix
    } else {
        Install-Spofix $sourceRoot
        Remove-Item -LiteralPath $errorFile -ErrorAction SilentlyContinue
        if (!$NoLaunch) {
            if ($Update) { Start-Process -FilePath $program -ArgumentList '--updates' }
            else { Start-Process -FilePath $program }
        }
        Write-Host 'Spofix installed.'
    }
} catch {
    if (!$Update) { throw }
    try {
        New-Item -Path (Split-Path -Parent $errorFile) -ItemType Directory -Force | Out-Null
        Set-Content -LiteralPath $errorFile -Value 'The last update could not finish.' -Encoding Ascii
        if ($locked -and !$NoLaunch -and (Test-Path -LiteralPath $program -PathType Leaf)) {
            Start-Process -FilePath $program -ArgumentList '--updates'
        }
    } catch { }
    Write-Error $_ -ErrorAction Continue
    exit 1
} finally {
    if ($cleanStage) { Remove-UpdateStage $sourceRoot }
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
