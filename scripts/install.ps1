param([string]$Root = (Split-Path -Parent $PSScriptRoot))

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

$installDir = Get-InstallDir
$driverDest = Join-Path $installDir "driver\$DriverName"
$appDest = Join-Path $installDir 'app'

$driverSrc = $null
foreach ($c in @("driver\$DriverName", "build\driver\$DriverName")) {
    $p = Join-Path $Root $c
    if (Test-Path (Join-Path $p "bin\win64\driver_$DriverName.dll")) { $driverSrc = $p; break }
}
$appSrc = $null
foreach ($c in @('app', 'build\app')) {
    $p = Join-Path $Root $c
    if (Test-Path (Join-Path $p 'OVR-TrackingOffset.exe')) { $appSrc = $p; break }
}
if (-not $driverSrc) { Fail 'Driver files not found. Run install.bat from the extracted release folder.' }
if (-not $appSrc) { Fail 'App files not found. Run install.bat from the extracted release folder.' }

Assert-SteamVRClosed

Write-Step "Copying driver: $driverSrc -> $driverDest"
Mirror-Folder $driverSrc $driverDest
Write-Step "Copying app: $appSrc -> $appDest"
Mirror-Folder $appSrc $appDest

$vrpathreg = Get-VrPathReg
foreach ($path in Get-ExternalDrivers) {
    if ((Split-Path -Leaf $path) -eq $DriverName -and -not (Same-Path $path $driverDest)) {
        Write-Step "Removing old driver registration: $path"
        & $vrpathreg removedriver $path | Out-Null
    }
}
if (-not (Get-ExternalDrivers | Where-Object { Same-Path $_ $driverDest })) {
    Write-Step "Registering driver: $driverDest"
    & $vrpathreg adddriver $driverDest | Out-Null
}
if (-not (Get-ExternalDrivers | Where-Object { Same-Path $_ $driverDest })) {
    Fail 'Driver registration failed (vrpathreg adddriver).'
}

$runtime = Get-SteamVRRuntime
$copied = Join-Path $runtime "drivers\$DriverName"
if (Test-Path $copied) {
    Write-Warning "A copy of the driver also exists in $copied. Remove it to avoid loading two copies."
}

$appExe = Join-Path $appDest 'OVR-TrackingOffset.exe'
$manifest = Join-Path $appDest 'manifest.vrmanifest'
Write-Step 'Registering the dashboard app with SteamVR'
$ok = Invoke-AppRegistration $appExe '--register'
if ($ok -and (Test-AppManifestRegistered $manifest)) {
    Write-Step 'App registered. It starts with SteamVR.'
} else {
    Write-Warning 'App registration failed. Start SteamVR, then run this once:'
    Write-Host "  `"$appExe`""
}

Write-Host ''
Write-Host 'Done.'
