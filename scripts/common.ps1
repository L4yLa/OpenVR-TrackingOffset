function Fail([string]$message) {
    Write-Host "ERROR: $message" -ForegroundColor Red
    exit 1
}

function Write-Step([string]$message) {
    Write-Host "- $message"
}

$DriverName = 'OVR-TrackingOffset'
$AppKey = 'l4yla.ovr_trackingoffset'

function Get-InstallDir {
    return (Join-Path $env:LOCALAPPDATA 'Programs\OVR-TrackingOffset')
}

function Same-Path([string]$a, [string]$b) {
    if (-not $a -or -not $b) { return $false }
    $fa = [System.IO.Path]::GetFullPath($a).TrimEnd('\')
    $fb = [System.IO.Path]::GetFullPath($b).TrimEnd('\')
    return $fa -ieq $fb
}

function Assert-SteamVRClosed {
    $names = @('vrserver', 'vrmonitor', 'vrcompositor', 'vrdashboard', 'OVR-TrackingOffset')
    $running = Get-Process -Name $names -ErrorAction SilentlyContinue
    if ($running) {
        $list = ($running | Select-Object -ExpandProperty ProcessName -Unique) -join ', '
        Fail "Close SteamVR first (running: $list)."
    }
}

function Get-SteamVRProcesses {
    $names = @('vrserver', 'vrmonitor', 'vrcompositor', 'vrdashboard', 'vrstartup', 'vrwebhelper')
    return @(Get-Process -Name $names -ErrorAction SilentlyContinue)
}

function Invoke-AppRegistration([string]$exe, [string]$argument) {
    if (-not (Test-Path $exe)) { return $false }
    $p = Start-Process -FilePath $exe -ArgumentList $argument -Wait -PassThru
    for ($i = 0; $i -lt 30 -and (Get-SteamVRProcesses).Count -gt 0; $i++) { Start-Sleep -Seconds 1 }
    return ($p.ExitCode -eq 0)
}

function Get-OpenVRPaths {
    $file = Join-Path $env:LOCALAPPDATA 'openvr\openvrpaths.vrpath'
    if (-not (Test-Path $file)) { Fail "SteamVR path file not found: $file. Start SteamVR once first." }
    return (Get-Content -Raw -Path $file | ConvertFrom-Json)
}

function Get-SteamVRRuntime {
    $paths = Get-OpenVRPaths
    foreach ($r in @($paths.runtime)) {
        if ($r -and (Test-Path (Join-Path $r 'bin\win64\vrpathreg.exe'))) { return $r }
    }
    Fail 'SteamVR runtime not found in openvrpaths.vrpath.'
}

function Get-VrPathReg {
    return (Join-Path (Get-SteamVRRuntime) 'bin\win64\vrpathreg.exe')
}

function Get-ExternalDrivers {
    $paths = Get-OpenVRPaths
    if ($null -eq $paths.external_drivers) { return @() }
    return @($paths.external_drivers | Where-Object { $_ })
}

function Get-OpenVRConfigDir {
    try {
        $file = Join-Path $env:LOCALAPPDATA 'openvr\openvrpaths.vrpath'
        foreach ($c in @((Get-Content -Raw -Path $file | ConvertFrom-Json).config)) {
            if ($c -and (Test-Path $c)) { return $c }
        }
    } catch {
    }
    return (Join-Path $env:LOCALAPPDATA 'openvr')
}

function Test-AppManifestRegistered([string]$manifest) {
    $config = Join-Path (Get-OpenVRConfigDir) 'appconfig.json'
    try {
        if (-not (Test-Path $config)) { return $false }
        $json = Get-Content -Raw -Path $config | ConvertFrom-Json
        foreach ($m in @($json.manifest_paths)) {
            if ($m -and (Same-Path $m $manifest)) { return $true }
        }
    } catch {
    }
    return $false
}

function Mirror-Folder([string]$src, [string]$dest) {
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    & robocopy $src $dest /MIR /NJH /NJS /NFL /NDL /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Fail "Copy failed ($src -> $dest, robocopy $LASTEXITCODE)." }
}
