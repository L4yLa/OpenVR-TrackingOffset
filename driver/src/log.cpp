#include "log.h"

#include <windows.h>
#include <share.h>

#include <cstdarg>
#include <cstdio>
#include <mutex>
#include <unordered_set>

namespace oto::log {
namespace {
constexpr long kMaxLogBytes = 1024 * 1024;

std::mutex g_mutex;
FILE* g_file = nullptr;
std::wstring g_path;
std::unordered_set<std::string> g_once;

void OpenLocked(bool rotate)
{
    if (g_path.empty()) {
        return;
    }
    if (rotate) {
        const std::wstring old = g_path + L".1";
        MoveFileExW(g_path.c_str(), old.c_str(), MOVEFILE_REPLACE_EXISTING);
    }
    g_file = _wfsopen(g_path.c_str(), L"ab", _SH_DENYNO);
}

void RotateIfNeededLocked()
{
    if (g_file == nullptr) {
        return;
    }
    if (std::ftell(g_file) < kMaxLogBytes) {
        return;
    }
    std::fclose(g_file);
    g_file = nullptr;
    OpenLocked(true);
}

const char* LevelName(Level level)
{
    switch (level) {
    case Level::Info: return "INFO";
    case Level::Warn: return "WARN";
    case Level::Error: return "ERROR";
    }
    return "?";
}

} // namespace

void Init(const std::wstring& path)
{
    std::lock_guard lock(g_mutex);
    g_path = path;

    WIN32_FILE_ATTRIBUTE_DATA attr{};
    bool rotate = false;
    if (GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &attr)) {
        rotate = attr.nFileSizeHigh != 0 || attr.nFileSizeLow >= static_cast<DWORD>(kMaxLogBytes);
    }
    OpenLocked(rotate);
}

void Shutdown()
{
    std::lock_guard lock(g_mutex);
    if (g_file != nullptr) {
        std::fclose(g_file);
        g_file = nullptr;
    }
}

void Write(Level level, const char* fmt, ...)
{
    char message[1024];
    va_list args;
    va_start(args, fmt);
    std::vsnprintf(message, sizeof(message), fmt, args);
    va_end(args);

    SYSTEMTIME st{};
    GetLocalTime(&st);

    std::lock_guard lock(g_mutex);
    if (g_file == nullptr) {
        return;
    }
    std::fprintf(g_file, "%04u-%02u-%02u %02u:%02u:%02u.%03u [%s] %s\n",
                 st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds,
                 LevelName(level), message);
    std::fflush(g_file);
    RotateIfNeededLocked();
}

bool Once(const std::string& key)
{
    std::lock_guard lock(g_mutex);
    return g_once.insert(key).second;
}

void Reset(const std::string& key)
{
    std::lock_guard lock(g_mutex);
    g_once.erase(key);
}

} // namespace oto::log
