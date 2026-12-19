# Building OVR-TrackingOffset

Requirements: Windows x64, Visual Studio 2022 (Desktop development with C++), CMake 3.24+, .NET 10 SDK.
Run the commands from the repository root.

## Driver

```
cmake -S driver -B build\driver -G "Visual Studio 17 2022" -A x64
cmake --build build\driver --config Release
```

The SteamVR driver folder is assembled in `build\driver\OVR-TrackingOffset`.
openvr_driver.h, nlohmann/json and MinHook are downloaded at configure time and verified by SHA-256 / commit.

## App

```
dotnet build app\OVR-TrackingOffset.csproj -c Release -o build\app
```

## Install

Close SteamVR and run `install.bat`. It takes the files from `build\driver\OVR-TrackingOffset` and `build\app`.
