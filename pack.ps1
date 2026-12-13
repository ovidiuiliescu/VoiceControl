param([string]$Version = '0.8.2')
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $tools = Join-Path $PSScriptRoot 'bin/pack-tools'
    $stage = Join-Path $PSScriptRoot ('bin/staging/' + [guid]::NewGuid().ToString('N'))
    $publish = Join-Path $stage 'app'
    $packages = Join-Path $stage 'packages'
    if (!(Test-Path -LiteralPath "$tools/vpk.exe")) {
        dotnet tool install vpk --tool-path $tools --version 1.2.161
        if ($LASTEXITCODE) { throw 'Could not install the packaging tool.' }
    }
    dotnet publish VoiceControl.csproj -c Release -r win-x64 --self-contained true -p:Version=$Version -p:DebugType=None -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true -o $publish
    if ($LASTEXITCODE) { throw 'Publish failed.' }
    $runtimeGuide = Get-Content -Raw -LiteralPath "$publish/licenses/WindowsRuntime.md"
    foreach ($dll in 'libgcc_s_seh-1.dll', 'libstdc++-6.dll', 'libwinpthread-1.dll') {
        $hash = (Get-FileHash -LiteralPath "$publish/$dll" -Algorithm SHA256).Hash
        $row = $runtimeGuide -split "`n" | Where-Object { $_.Contains($dll) }
        if ($row -notmatch $hash -or !$row) { throw "Review runtime sources for $dll and update docs/WindowsRuntime.md." }
    }
    foreach ($file in 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.txt', 'licenses/Inter.txt',
        'licenses/GPL-3.0.txt', 'licenses/GCC-Runtime-Exception.txt', 'licenses/winpthreads.txt',
        'licenses/dotnet-Notices.txt', 'licenses/SkiaSharp-HarfBuzzSharp-Notices.txt',
        'licenses/ONNX-Runtime-Notices.txt', 'licenses/Tensors-Notices.txt',
        'Assets/Silero-LICENSE', 'Assets/Voice-Samples-LICENSE.txt', 'Assets/bryce.wav', 'Assets/ljspeech.wav') {
        if (!(Get-Item -LiteralPath "$publish/$file").Length) { throw "Missing or empty file in release: $file" }
    }
    & "$tools/vpk.exe" pack --packId VoiceControl --packTitle VoiceControl --packVersion $Version --packDir $publish --mainExe VoiceControl.exe --icon "$PSScriptRoot/Assets/VoiceControl.ico" --runtime win-x64 --framework vcredist143-x64 --outputDir $packages
    if ($LASTEXITCODE) { throw 'Packaging failed.' }
    $release = New-Item -ItemType Directory -Force Releases
    $setup = Get-ChildItem -LiteralPath $packages -Filter '*-Setup.exe' -File
    if ($setup.Count -ne 1) { throw 'Expected one setup executable.' }
    Copy-Item -LiteralPath $setup.FullName -Destination "$($release.FullName)/VoiceControl-Setup.exe" -Force
    Get-FileHash -LiteralPath "$($release.FullName)/VoiceControl-Setup.exe" | Format-List
}
finally { Pop-Location }
