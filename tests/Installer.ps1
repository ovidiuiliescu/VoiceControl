# Opt-in Windows integration test. Velopack temporarily registers shortcuts and
# an uninstall entry for the current user, even with a custom install location.
param([string]$Version = '0.8.2', [switch]$CheckWindow)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell on Windows.' }
$repo = Split-Path -Parent $PSScriptRoot
if ($CheckWindow -and (Get-Process -Name VoiceControl -ErrorAction SilentlyContinue)) {
    throw 'Close VoiceControl before using -CheckWindow.'
}
$setup = Get-Item -LiteralPath "$repo/Releases/VoiceControl-Setup.exe"
$model = 'vosk-model-small-en-us-0.15'
$modelDir = "$repo/bin/test-data/models/$model"
if (!(Test-Path -LiteralPath "$modelDir/am/final.mdl")) { throw 'Run ./test.ps1 -DownloadModels first.' }
$vc = Get-ItemProperty 'HKLM:/SOFTWARE/Microsoft/VisualStudio/14.0/VC/Runtimes/x64'
if (!$vc.Installed -or $vc.Minor -lt 30) { throw 'Install the Visual C++ 2022 x64 runtime before testing.' }

$registration = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/VoiceControl'
$links = foreach ($folder in 'DesktopDirectory', 'Programs', 'StartMenu') {
    Join-Path ([Environment]::GetFolderPath($folder)) 'VoiceControl.lnk'
}
foreach ($location in @($registration, "$env:LOCALAPPDATA/VoiceControl") + $links) {
    if (Test-Path -LiteralPath $location) { throw "Existing VoiceControl installation or shortcut at $location" }
}

$scratch = (New-Item -ItemType Directory -Path "$repo/bin/setup-test-$([guid]::NewGuid().ToString('N'))").FullName
$root = Join-Path $scratch 'Test Installation'
$updater = Join-Path $root 'Update.exe'
$exe = Join-Path $root 'current/VoiceControl.exe'
$previous = $env:VOICECONTROL_HOME
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    $env:VOICECONTROL_HOME = Join-Path $scratch 'data'
    $env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path "$scratch/temp").FullName
    New-Item -ItemType Directory -Path "$env:VOICECONTROL_HOME/models" | Out-Null
    Copy-Item -LiteralPath $modelDir -Destination "$env:VOICECONTROL_HOME/models" -Recurse
    Write-Output "Testing $((Get-FileHash $setup.FullName).Hash) in $scratch"
    $run = Start-Process -FilePath $setup.FullName -WindowStyle Hidden -Wait -PassThru -ArgumentList (
        '--silent --installto "{0}" --log "{1}\setup.log"' -f $root, $scratch)
    if ($run.ExitCode -ne 0) { throw "Installer failed with exit code $($run.ExitCode)" }
    $entry = Get-ItemProperty -LiteralPath $registration
    if ($entry.InstallLocation -ne $root -or $entry.DisplayVersion -ne $Version -or
        $entry.QuietUninstallString -ne ('"{0}" --uninstall --silent' -f $updater)) {
        throw 'Unexpected Windows uninstall registration.'
    }
    $shell = New-Object -ComObject WScript.Shell
    $created = @($links | Where-Object { Test-Path -LiteralPath $_ })
    if ($created.Count -ne 2 -or $created -notcontains $links[0]) { throw 'Missing desktop or Start menu link.' }
    foreach ($link in $created) {
        if ($shell.CreateShortcut($link).TargetPath -ne $exe) { throw "Wrong shortcut target for $link" }
    }
    foreach ($file in 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.txt', 'licenses/WindowsRuntime.md',
        'licenses/GCC-Runtime-Exception.txt', 'licenses/GPL-3.0.txt', 'Assets/Voice-Samples-LICENSE.txt') {
        if (!(Get-Item -LiteralPath "$root/current/$file").Length) { throw "Missing $file" }
    }
    Write-Output "Version $Version, uninstall entry, shortcuts and notices verified."
    $output = "$scratch/benchmark.txt"
    $run = Start-Process -FilePath $exe -ArgumentList "--benchmark $model cpu" -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $output -RedirectStandardError "$scratch/benchmark-errors.txt"
    if ($run.ExitCode -ne 0) { throw "Installed application exited with $($run.ExitCode)" }
    $result = Get-Content -LiteralPath $output -Tail 1 | ConvertFrom-Json
    if ($result.Correct -ne 20 -or $result.Count -ne 20) { throw 'Installed Vosk benchmark failed.' }
    Write-Output 'Installed Vosk benchmark passed 20/20.'
    if ($CheckWindow) {
        $scripts = Join-Path $scratch 'Scripts'
        $settings = @{
            ScriptDirectory = $scripts
            SampleMode = $true
            Profiles = @(@{ Name = 'Gaming'; Enabled = @() })
        }
        $settings | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath "$env:VOICECONTROL_HOME/library.json"
        $app = Start-Process -FilePath $exe -ArgumentList '--restart-paused' -WindowStyle Hidden -PassThru
        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        do {
            Start-Sleep -Milliseconds 250
            $app.Refresh()
        } until ($app.HasExited -or $app.MainWindowHandle -ne 0 -or [DateTime]::UtcNow -gt $deadline)
        if ($app.HasExited -or $app.MainWindowTitle -ne 'VoiceControl' -or !$app.Responding) {
            throw 'The installed desktop window did not start.'
        }
        $state = Get-Content -Raw -Encoding UTF8 -LiteralPath "$scripts/app-state.json" | ConvertFrom-Json
        if (!$state.loaded -or $state.activeProfile -ne 'Gaming') { throw 'The isolated scripts folder did not load.' }
        if ($state.profiles.Gaming.enabledScripts -notcontains 'take-screenshot.lua' -or
            !(Test-Path -LiteralPath "$scripts/take-screenshot.lua")) { throw 'Missing bundled screenshot command.' }
        if (!$app.CloseMainWindow() -or !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) {
            throw 'The installed window did not close normally.'
        }
        Write-Output 'Installed desktop window opened, loaded the test profile and closed normally.'
    }
}
finally {
    try {
        if (Test-Path -LiteralPath $updater) {
            $run = Start-Process -FilePath $updater -ArgumentList '--uninstall --silent' -WindowStyle Hidden -Wait -PassThru
            if ($run.ExitCode -ne 0) { throw "Uninstaller failed with exit code $($run.ExitCode)" }
        }
    }
    finally {
        $env:VOICECONTROL_HOME = $previous
        $env:TEMP = $oldTemp
        $env:TMP = $oldTmp
    }
}
foreach ($location in @($registration, $exe, $updater) + $links) {
    if (Test-Path -LiteralPath $location) { throw "Uninstall left $location behind." }
}
Write-Output 'Application, updater, registration and shortcuts removed.'
