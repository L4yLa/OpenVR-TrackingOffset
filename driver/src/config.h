#pragma once

#include <string>

#include <nlohmann/json.hpp>

#include "offset_store.h"

namespace oto {
enum class ConfigState {
    Ok,
    Broken,
    UnsupportedVersion,
};

const char* ConfigStateName(ConfigState state);

struct ConfigLoadResult {
    ConfigState state = ConfigState::Ok;
    OffsetMap offsets;
    bool dropMismatchedPoses = false;
};

ConfigLoadResult LoadConfig(const std::wstring& path);

bool SaveConfig(const std::wstring& path, const OffsetMap& offsets, bool dropMismatchedPoses, std::string& error);

bool BackupBrokenConfig(const std::wstring& path);

bool OffsetFromJson(const nlohmann::json& j, OffsetValues& out);
nlohmann::json OffsetToJson(const OffsetValues& v);

} // namespace oto
