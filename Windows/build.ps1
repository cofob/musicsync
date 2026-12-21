param(
    [string]$Publisher = 'CN=MusicSync',
    [string]$CertificateThumbprint,
    [string]$FFmpeg,
    [string]$FFmpegLicense,
    [string]$MakeNSIS,
    [string]$Wix,
    [switch]$SmokeTest,
    [switch]$RendererTest
)
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot/.."
function Check-Exit {
    if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code $LASTEXITCODE" }
}
swift test --build-system native -j 6
Check-Exit
swift build -c release --product MusicSyncCore
Check-Exit
swift build -c release --product MilkDropCore
Check-Exit
$bin = swift build -c release --show-bin-path
Check-Exit
$runtime = ($env:PATH.Split(";") | Where-Object { $_ -and (Test-Path (Join-Path $_ "swiftCore.dll")) } | Select-Object -First 1)
if (!$runtime) { throw "Swift runtime missing from PATH" }
$stage = Join-Path $PSScriptRoot 'runtime'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item "$runtime/*.dll" $stage -Force
Copy-Item "$bin/MusicSyncCore.dll","$bin/MilkDropCore.dll","$bin/MilkDropCore.lib" $stage -Force
cmake -S Windows/Visualizer -B build/direct -G "Visual Studio 17 2022" -A x64
Check-Exit
cmake --build build/direct --config Release --target MusicSyncVisualizer --parallel
Check-Exit
Copy-Item build/direct/runtime/MusicSyncVisualizer.dll $stage -Force
if ($FFmpeg) {
    $FFmpeg = (Resolve-Path $FFmpeg).Path
    $env:PATH = "$(Split-Path $FFmpeg);$env:PATH"
    $env:MUSICSYNC_TEST_AUDIO = Join-Path $PWD 'build/tone.wav'
    & $FFmpeg -v error -y -f lavfi -i sine=frequency=440:duration=1 $env:MUSICSYNC_TEST_AUDIO
    Check-Exit
    if ($SmokeTest) {
        $env:MUSICSYNC_TEST_VIDEO = Join-Path $PWD 'build/colors.mp4'
        & $FFmpeg -nostdin -v error -y -f lavfi -i testsrc2=s=416x240:duration=32:rate=15 -c:v libx264 -movflags +faststart -preset ultrafast -crf 26 $env:MUSICSYNC_TEST_VIDEO
        Check-Exit
    }
}
$env:PATH = "$stage;$env:PATH"
if ($RendererTest) {
    cmake --build build/direct --config Release --target RendererTests --parallel
    Check-Exit
    & build/direct/runtime/RendererTests.exe
    Check-Exit
}
dotnet run --project Windows/Tests -c Release
Check-Exit
$out = Join-Path $PWD "build/windows-$([guid]::NewGuid())"
dotnet publish Windows/App -c Release -r win-x64 -o $out
Check-Exit
if ($FFmpeg) {
    Copy-Item $FFmpeg "$out/ffmpeg.exe"
    if ($FFmpegLicense) { Copy-Item $FFmpegLicense "$out/FFmpeg-LICENSE.txt" }
    else { Write-Warning 'Include the license of your FFmpeg distribution before redistribution.' }
}
Copy-Item Windows/README.md $out
Copy-Item LICENSE "$out/LICENSE.txt"
Copy-Item .build/checkouts/swift-crypto/LICENSE.txt "$out/swift-crypto-LICENSE.txt"
Copy-Item .build/checkouts/swift-crypto/NOTICE.txt "$out/swift-crypto-NOTICE.txt"
function Test-MusicSyncWindow([string[]]$Arguments,[string]$Marker) {
    $app = Start-Process "$out/MusicSync.exe" -WorkingDirectory $out -ArgumentList $Arguments -PassThru
    if (!$app.WaitForExit(230000)) {
        $app.Kill()
        throw "Windows UI smoke test timed out"
    }
    $result = Get-Content "$env:TEMP/MusicSync-smoke-$($app.Id)/result.txt"
    $result | Write-Host
    if ($app.ExitCode -ne 0 -or $result[-1] -ne 'PASS' -or !($result -match [regex]::Escape($Marker))) {
        throw 'Windows UI smoke test failed'
    }
}
if ($SmokeTest) { Test-MusicSyncWindow @('--smoke-test') 'Swift recommendations' }
if ($RendererTest) {
    $env:MUSICSYNC_SCREENSHOTS = '1'
    $env:MUSICSYNC_RENDERER_CHECK = Join-Path $PWD 'Renderer/Tests/Corners.milk'
    Test-MusicSyncWindow @('--smoke-test','--gpu-test') 'Live resize complete'
    $env:MUSICSYNC_RENDERER_CHECK = $null
    $env:MUSICSYNC_RENDERER_CONTROLS = '1'
    Test-MusicSyncWindow @('--smoke-test','--gpu-test') 'standalone source picker'
    $env:MUSICSYNC_RENDERER_CONTROLS = $null
}
tar.exe -a -cf build/MusicSync-win-x64.zip -C $out .
Check-Exit
$installers = @()
function New-MusicSyncInstaller([string]$Compiler,[string]$Extension) {
    $compilerPath = (Get-Command $Compiler -CommandType Application -ErrorAction Stop).Source
    $outputPath = Join-Path $PWD "build/MusicSync-Setup-x64.$Extension"
    dotnet run --file Windows/BuildInstaller.cs -- $out $outputPath $compilerPath | Out-Host
    Check-Exit
    if (!(Test-Path $outputPath -PathType Leaf)) { throw "Missing $outputPath" }
    return $outputPath
}
if ($MakeNSIS) { $installers += New-MusicSyncInstaller $MakeNSIS 'exe' }
if ($Wix) { $installers += New-MusicSyncInstaller $Wix 'msi' }
[xml]$manifest = Get-Content -Raw Windows/AppxManifest.xml
$manifest.Package.Identity.Publisher = $Publisher
$manifest.Save("$out/AppxManifest.xml")
$sdk = Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/makeappx.exe" |
    Sort-Object FullName -Descending | Select-Object -First 1
if (!$sdk) { throw 'Windows SDK MakeAppx not found' }
& $sdk.FullName pack /d $out /p build/MusicSync.msix /o
Check-Exit
if ($CertificateThumbprint) {
    foreach ($package in @('build/MusicSync.msix') + $installers) {
        & "$($sdk.DirectoryName)/signtool.exe" sign /fd SHA256 /sha1 $CertificateThumbprint $package
        Check-Exit
    }
}
Write-Host "Portable application: $out/MusicSync.exe"
foreach ($path in $installers) { Get-FileHash -Path $path -Algorithm SHA256 }
if ($MakeNSIS -and $Wix) {
    & "$PSScriptRoot/TestInstallers.ps1" -Published $out -Exe build/MusicSync-Setup-x64.exe -Msi build/MusicSync-Setup-x64.msi
}
