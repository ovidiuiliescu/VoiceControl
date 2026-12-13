param(
    [switch]$Speech,
    [switch]$DownloadModels,
    [switch]$Gpu,
    [switch]$Microphone,
    [string]$VoskPath,
    [string]$WhisperPath
)

$ErrorActionPreference = 'Stop'
function Invoke-VoiceTest([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE) { throw "Failed to run dotnet $Arguments" }
}

$previous = $env:VOICECONTROL_HOME
Push-Location $PSScriptRoot
try {
    $env:VOICECONTROL_HOME = Join-Path $PSScriptRoot 'bin/test-data'
    $replay = 'tests/Replay/bin/Release/net10.0/Replay.dll'
    $layout = 'tests/Layout/bin/Release/net10.0/Layout.dll'
    Invoke-VoiceTest @('test', 'VoiceControl.sln', '-c', 'Release')
    Invoke-VoiceTest @('run', '-c', 'Release', '--project', 'tests/Replay')
    Invoke-VoiceTest @('run', '-c', 'Release', '--project', 'tests/Layout')
    Invoke-VoiceTest @($layout, '--restart-test')
    if ($DownloadModels) {
        Invoke-VoiceTest @($replay, '--download-small')
        Invoke-VoiceTest @($replay, '--download-tiny')
    }
    if ($Speech -or $DownloadModels -or $Gpu -or $Microphone -or $VoskPath -or $WhisperPath) {
        if (!$VoskPath) { $VoskPath = Join-Path $env:VOICECONTROL_HOME 'models/vosk-model-small-en-us-0.15' }
        if (!$WhisperPath) {
            $WhisperPath = Join-Path $env:VOICECONTROL_HOME 'models/tiny.en.bin'
            if (!(Test-Path -LiteralPath $WhisperPath)) { $WhisperPath = 'bin/models/tiny.en.bin' }
        }
        if (!(Test-Path -LiteralPath $VoskPath) -or !(Test-Path -LiteralPath $WhisperPath)) {
            throw 'Supply -VoskPath and -WhisperPath or run with -DownloadModels.'
        }
        Invoke-VoiceTest @($replay, $VoskPath)
        Invoke-VoiceTest @($replay, $VoskPath, 'tests/leading-words')
        Invoke-VoiceTest @($layout, $VoskPath, '--console-replay')
        Invoke-VoiceTest @($replay, $VoskPath, '--console-stress')
        Invoke-VoiceTest @('run', '-c', 'Release', '--project', 'tests/VoiceComparison', '--', $VoskPath)
        Invoke-VoiceTest @($replay, $VoskPath, 'cpu')
        if ($Gpu) {
            Invoke-VoiceTest @($replay, $WhisperPath, '--interrupt')
            if ($Microphone) { Invoke-VoiceTest @($layout, $WhisperPath, '--listener-benchmark') }
            else { Invoke-VoiceTest @($layout, $WhisperPath) }
        }
        else {
            Invoke-VoiceTest @($replay, $WhisperPath, '--interrupt', '--cpu-only')
            Invoke-VoiceTest @($replay, $WhisperPath, 'cpu')
            if ($Microphone) { Invoke-VoiceTest @($replay, '--check-device') }
        }
    }
    Write-Output 'VoiceControl regression checks passed.'
}
finally {
    $env:VOICECONTROL_HOME = $previous
    Pop-Location
}
