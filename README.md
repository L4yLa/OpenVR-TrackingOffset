# OVR-TrackingOffset

Applies a local rotation / position offset to individual SteamVR devices (controllers, trackers, HMD).
Use it to compensate grip-angle differences between controller models or the mounting angle of a tracker.

The offset is applied in the device's own axes (the axes of the model SteamVR draws), on top of whatever
the device driver already reports. It works for every SteamVR application because it is applied inside SteamVR.

## Requirements

- Windows 10/11 x64, SteamVR
- .NET 10 Runtime, x64 (for the dashboard app): [download](https://dotnet.microsoft.com/download/dotnet/10.0).
  Install either ".NET Runtime" or ".NET Desktop Runtime" (Windows, x64).

## Install / update

1. Download `OVR-TrackingOffset-<version>.zip` from [Releases](https://github.com/L4yLa/OpenVR-TrackingOffset/releases) and extract it.
2. Close SteamVR.
3. Run `install.bat` in the extracted folder. It installs the driver and the dashboard app to
   `%LOCALAPPDATA%\Programs\OVR-TrackingOffset` and registers both with SteamVR.
4. Start SteamVR.

If the app registration fails, `install.bat` says so. Then start SteamVR and run
`%LOCALAPPDATA%\Programs\OVR-TrackingOffset\app\OVR-TrackingOffset.exe` once; it registers itself.

The extracted folder can be deleted after installing.
To update, extract the new version and run its `install.bat` (SteamVR closed). Settings are kept.

## Use

Open the SteamVR dashboard and select **OVR-TrackingOffset** at the bottom.
Select a device on the left, then adjust Yaw / Pitch / Roll (degrees) and X / Y / Z (millimeters):

- drag the slider (rotation: -180 to +180, position: -100 to +100 mm),
- use the step buttons (rotation: 1 / 10 degrees, position: 1 / 10 mm), or
- tap the value to type it with the SteamVR keyboard (position up to 500 mm).

Changes apply immediately; the device model shown by SteamVR moves with them.
While the dashboard is open, the selected controller or tracker shows rings (rotation axes) and arrows (+X / +Y / +Z);
the axis you changed last is colored (X red, Y green, Z blue).
**Enabled** turns the offset of the device on or off, **Reset** sets all values to zero.

Axes are the device's own:
- +Yaw turns the device to the left (about +Y), applied first
- +Pitch raises the front (about +X), applied second
- +Roll tilts it to the left (about +Z), applied last
- +X right, +Y up, +Z backward

Offsets are saved per device serial number, so each controller or tracker keeps its own values.

## Uninstall

Close SteamVR and run `uninstall.bat` from the release folder. It removes everything this tool added:

- the dashboard app registration and the driver registration in SteamVR,
- the install folder `%LOCALAPPDATA%\Programs\OVR-TrackingOffset`,
- the settings and logs in `%LOCALAPPDATA%\OVR-TrackingOffset` (saved offsets are lost).

## Build

See [BUILD.md](BUILD.md).

## Third-party components

| Component | Used by | License |
|---|---|---|
| OpenVR SDK (headers, `openvr_api.dll`) | driver, app | BSD-3-Clause |
| MinHook | driver | BSD-2-Clause |
| nlohmann/json | driver | MIT |
| OVRSharp | app | MIT |
| SkiaSharp | app | MIT |
| Vortice.Windows, Vortice.Mathematics | app | MIT |
| SharpGen.Runtime | app | MIT |

The release package contains the license texts in the `licenses` folder.

## License

MIT. See [LICENSE](LICENSE).
