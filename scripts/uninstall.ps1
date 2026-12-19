$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

$installDir = Get-InstallDir
$dataDir = Join-Path $env:LOCALAPPDATA 'OVR-TrackingOffset'
$manifest = Join-Path $installDir 'app\manifest.vrmanifest'
$appExe = Join-Path $installDir 'app\OVR-TrackingOffset.exe'

Assert-SteamVRClosed

if (Test-AppManifestRegistered $manifest) {
    Write-Step 'Unregistering the dashboard app from SteamVR'
    Invoke-AppRegistration $appExe '--unregister' | Out-Null
    if (Test-AppManifestRegistered $manifest) {
        Fail ("The dashboard app is still registered with SteamVR. Start SteamVR, run`n" +
              "  `"$appExe`" --unregister`nthen close SteamVR and run this again.")
    }
}

Assert-SteamVRClosed

$vrpathreg = Get-VrPathReg
foreach ($path in Get-ExternalDrivers) {
    if ((Split-Path -Leaf $path) -eq $DriverName) {
        Write-Step "Removing driver registration: $path"
        & $vrpathreg removedriver $path | Out-Null
    }
}

$configDir = Get-OpenVRConfigDir
$leftovers = @($installDir, $dataDir, (Join-Path $configDir "vrappconfig\$AppKey.vrappconfig"), (Join-Path $configDir $DriverName))
$leftovers += @(Get-ChildItem -Path $configDir -Filter 'vrclient_OVR-TrackingOffset*.txt' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
foreach ($item in $leftovers) {
    if (Test-Path $item) {
        Write-Step "Deleting $item"
        Remove-Item -Recurse -Force -Path $item
    }
}

Write-Host ''
Write-Host 'Done.'
