# Run the shipping installers without registering software in the user's profile.
param(
    [Parameter(Mandatory)][string]$Published,
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Msi
)
$ErrorActionPreference = 'Stop'
$Published = (Resolve-Path -LiteralPath $Published).Path.TrimEnd('\')
$Exe = (Resolve-Path -LiteralPath $Exe).Path
$Msi = (Resolve-Path -LiteralPath $Msi).Path
# Leave space under MAX_PATH for long original MilkDrop preset names.
$root = Join-Path $env:TEMP ([IO.Path]::GetRandomFileName())
$portable = Join-Path $root 'Test EXE'
$layout = Join-Path $root 'MSI'

function Invoke-Package([string]$File, [string[]]$Arguments, [int]$Expected = 0) {
    $p = Start-Process $File -ArgumentList $Arguments -WorkingDirectory $root -Wait -PassThru
    if ($p.ExitCode -ne $Expected) { throw "$File returned $($p.ExitCode), expected $Expected" }
}

New-Item $root -ItemType Directory | Out-Null
New-Item $portable -ItemType Directory | Out-Null
try {
    $arguments = @('/S','/PORTABLE',"/D=$portable")
    Invoke-Package $Exe $arguments
    $marker = Get-Content -LiteralPath "$portable\MusicSync.install" -Raw
    if ($marker -notmatch 'Portable=1') { throw 'Expected a portable copy' }
    $lock = [IO.File]::OpenRead("$portable\MusicSync.exe")
    try { Invoke-Package $Exe $arguments 3 } finally { $lock.Dispose() }

    Invoke-Package 'msiexec.exe' @('/a',('"{0}"' -f $Msi),'/qn','/norestart',('TARGETDIR="{0}"' -f $layout))
    $apps = @(Get-ChildItem -LiteralPath $layout -Recurse -Filter MusicSync.exe -File)
    if ($apps.Count -ne 1) { throw 'Invalid Windows Installer layout' }
    $installed = $apps[0].Directory.FullName
    $files = @(Get-ChildItem -LiteralPath $Published -Recurse -File |
        Where-Object { $_.Extension -ne '.pdb' -and $_.Name -ne 'AppxManifest.xml' })
    foreach ($file in $files) {
        $path = $file.FullName.Substring(1+$Published.Length)
        $expected = (Get-FileHash -LiteralPath $file.FullName).Hash
        foreach ($dir in $portable,$installed) {
            if ((Get-FileHash -LiteralPath (Join-Path $dir $path)).Hash -ne $expected) {
                throw "Package content mismatch for $dir\$path"
            }
        }
    }
    if ((Get-FileHash "$portable\MusicSync.ico").Hash -ne (Get-FileHash "$installed\MusicSync.ico").Hash) {
        throw 'Package icons differ'
    }

    $keep = Join-Path $portable 'my files.txt'
    Set-Content -LiteralPath $keep -Value 'keep'
    Invoke-Package "$portable\Uninstall.exe" @('/S')
    for ($i=0; $i -lt 100 -and (Test-Path "$portable\Uninstall.exe"); $i++) {
        Start-Sleep -Milliseconds 100
    }
    if (@(Get-ChildItem $portable -Force).Count -ne 1 -or (Get-Content $keep) -ne 'keep') {
        throw 'Unexpected files after removing MusicSync'
    }
    Invoke-Package $Exe $arguments 2
    Write-Host "Verified $($files.Count) published files, icon, update protection and removal"
} finally {
    Remove-Item -LiteralPath $root -Force -Recurse
}
