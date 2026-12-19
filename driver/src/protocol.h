#pragma once

// Keep in sync with app/Protocol.cs.
namespace oto {
inline constexpr const char* kDriverVersion = "0.3.0";

inline constexpr int kProtocolVersion = 3;

inline constexpr const wchar_t* kPipeName = L"\\\\.\\pipe\\OVR-TrackingOffset";

inline constexpr const wchar_t* kDataFolderName = L"OVR-TrackingOffset";

inline constexpr int kConfigVersion = 2;

inline constexpr double kMaxAngleDeg = 180.0;
inline constexpr double kMaxTranslationMm = 500.0;

} // namespace oto
