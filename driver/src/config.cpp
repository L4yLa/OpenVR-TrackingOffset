#include "config.h"

#include <windows.h>

#include <cstdio>
#include <filesystem>
#include <fstream>
#include <sstream>

#include "log.h"
#include "protocol.h"
#include "util.h"

namespace oto {
namespace {
bool ReadNumber(const nlohmann::json& j, const char* key, double& out)
{
    const auto it = j.find(key);
    if (it == j.end()) {
        return true;
    }
    if (!it->is_number()) {
        return false;
    }
    out = it->get<double>();
    return true;
}

bool TransformFromJson(const nlohmann::json& j, Transform& out)
{
    if (!j.is_object()) {
        return false;
    }
    return ReadNumber(j, "yaw", out.yaw) && ReadNumber(j, "pitch", out.pitch) && ReadNumber(j, "roll", out.roll) &&
           ReadNumber(j, "x", out.x) && ReadNumber(j, "y", out.y) && ReadNumber(j, "z", out.z);
}

nlohmann::json TransformToJson(const Transform& v)
{
    return nlohmann::json{
        {"yaw", v.yaw},
        {"pitch", v.pitch},
        {"roll", v.roll},
        {"x", v.x},
        {"y", v.y},
        {"z", v.z},
    };
}

} // namespace

const char* ConfigStateName(ConfigState state)
{
    switch (state) {
    case ConfigState::Ok: return "ok";
    case ConfigState::Broken: return "broken";
    case ConfigState::UnsupportedVersion: return "unsupported_version";
    }
    return "unknown";
}

bool OffsetFromJson(const nlohmann::json& j, OffsetValues& out)
{
    if (!j.is_object()) {
        return false;
    }
    OffsetValues v;
    if (const auto it = j.find("enabled"); it != j.end()) {
        if (!it->is_boolean()) {
            return false;
        }
        v.enabled = it->get<bool>();
    }
    if (const auto it = j.find("local"); it != j.end()) {
        if (!TransformFromJson(*it, v.local)) {
            return false;
        }
    } else if (!TransformFromJson(j, v.local)) {
        return false;
    }
    if (const auto it = j.find("world"); it != j.end() && !TransformFromJson(*it, v.world)) {
        return false;
    }
    out = Sanitize(v);
    return true;
}

nlohmann::json OffsetToJson(const OffsetValues& v)
{
    return nlohmann::json{
        {"enabled", v.enabled},
        {"local", TransformToJson(v.local)},
        {"world", TransformToJson(v.world)},
    };
}

ConfigLoadResult LoadConfig(const std::wstring& path)
{
    ConfigLoadResult result;

    std::ifstream file(std::filesystem::path(path), std::ios::binary);
    if (!file) {
        OTO_LOGI("No config file yet; starting with no offsets.");
        return result;
    }
    std::stringstream buffer;
    buffer << file.rdbuf();

    const nlohmann::json root = nlohmann::json::parse(buffer.str(), nullptr, false);
    if (root.is_discarded() || !root.is_object()) {
        OTO_LOGE("Config file could not be parsed; it will be backed up before the next save.");
        result.state = ConfigState::Broken;
        return result;
    }

    const auto version = root.find("version");
    if (version == root.end() || !version->is_number_integer()) {
        OTO_LOGE("Config file has no valid version; it will be backed up before the next save.");
        result.state = ConfigState::Broken;
        return result;
    }
    if (version->get<int>() > kConfigVersion) {
        OTO_LOGE("Config file version %d is newer than supported (%d); it will not be modified.",
                 version->get<int>(), kConfigVersion);
        result.state = ConfigState::UnsupportedVersion;
        return result;
    }

    const auto devices = root.find("devices");
    if (devices == root.end()) {
        return result;
    }
    if (!devices->is_object()) {
        OTO_LOGE("Config file 'devices' is not an object; it will be backed up before the next save.");
        result.state = ConfigState::Broken;
        return result;
    }

    for (const auto& [serial, entry] : devices->items()) {
        OffsetValues v;
        if (serial.empty() || !OffsetFromJson(entry, v)) {
            OTO_LOGW("Skipping invalid config entry for serial '%s'.", serial.c_str());
            continue;
        }
        result.offsets[serial] = v;
    }
    OTO_LOGI("Loaded offsets for %zu device(s).", result.offsets.size());
    return result;
}

bool SaveConfig(const std::wstring& path, const OffsetMap& offsets, std::string& error)
{
    nlohmann::json devices = nlohmann::json::object();
    for (const auto& [serial, v] : offsets) {
        devices[serial] = OffsetToJson(v);
    }
    const nlohmann::json root{
        {"version", kConfigVersion},
        {"devices", devices},
    };
    const std::string text = root.dump(2);

    const std::wstring tmp = path + L".tmp";
    {
        std::ofstream file(std::filesystem::path(tmp), std::ios::binary | std::ios::trunc);
        if (!file) {
            error = "cannot open temp file";
            return false;
        }
        file << text;
        file.flush();
        if (!file) {
            error = "cannot write temp file";
            return false;
        }
    }
    if (!MoveFileExW(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        error = "cannot replace config file (error " + std::to_string(GetLastError()) + ")";
        DeleteFileW(tmp.c_str());
        return false;
    }
    error.clear();
    return true;
}

bool BackupBrokenConfig(const std::wstring& path)
{
    SYSTEMTIME st{};
    GetLocalTime(&st);
    wchar_t suffix[64];
    std::swprintf(suffix, 64, L".broken-%04u%02u%02u-%02u%02u%02u",
                  st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond);
    const std::wstring backup = path + suffix;
    if (!MoveFileExW(path.c_str(), backup.c_str(), MOVEFILE_WRITE_THROUGH)) {
        OTO_LOGE("Failed to back up broken config (error %lu).", GetLastError());
        return false;
    }
    OTO_LOGW("Broken config backed up to %s", WideToUtf8(backup).c_str());
    return true;
}

} // namespace oto
