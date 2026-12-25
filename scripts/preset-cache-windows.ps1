# Makes the shaders of the preset cache for Windows, the projector and the web. Run it on Windows after Windows/build.ps1, which
# prepares the compiler and MilkDropCore.dll. Then copy the output folder to the Mac and pass it to scripts/preset-cache.sh --shaders.
# A second run does only what is missing.
#   ./scripts/preset-cache-windows.ps1 -Out C:/preset-shaders -Pack C:/presets-cream-of-the-crop
param(
    [Parameter(Mandatory)][string]$Out,
    # The folder of the pack, at the commit in Sources/MilkDropKit/Library/PresetPack.swift. Without it, only the built-in presets.
    [string]$Pack,
    [string]$Build = "$PSScriptRoot/../build/direct",
    [string]$Runtime = "$PSScriptRoot/../Windows/runtime",
    [int]$Jobs = [Math]::Max(1, [Environment]::ProcessorCount / 2)
)
$ErrorActionPreference = 'Stop'
$resources = Resolve-Path "$PSScriptRoot/../Sources/MilkDropKit/Resources"
cmake --build $Build --config Release --target PresetShaders
if ($LASTEXITCODE) { throw 'PresetShaders does not build' }
$program = Get-ChildItem $Build -Recurse -Filter PresetShaders.exe | Select-Object -First 1 -ExpandProperty FullName
if (!$program) { throw "No PresetShaders.exe in $Build" }
$null = New-Item -ItemType Directory -Force $Out
$folders = @("$resources/Presets") + @($Pack | Where-Object { $_ })
$presets = Get-ChildItem $folders -Recurse -Filter *.milk | ForEach-Object FullName
[IO.File]::WriteAllLines("$Out/presets.txt", [string[]]$presets)
$env:PATH = "$(Resolve-Path $Runtime);$env:PATH"
& $program "$Out/presets.txt" "$resources/Textures" $Out $Jobs
if ($LASTEXITCODE) { throw 'Some presets have no answer. Run it again' }
