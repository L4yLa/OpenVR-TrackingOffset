#pragma once

#include <string>

// Not for use in the pose hook.
namespace oto::log {
enum class Level { Info, Warn, Error };

void Init(const std::wstring& path);
void Shutdown();

void Write(Level level, const char* fmt, ...);

bool Once(const std::string& key);

void Reset(const std::string& key);

} // namespace oto::log

#define OTO_LOGI(...) ::oto::log::Write(::oto::log::Level::Info, __VA_ARGS__)
#define OTO_LOGW(...) ::oto::log::Write(::oto::log::Level::Warn, __VA_ARGS__)
#define OTO_LOGE(...) ::oto::log::Write(::oto::log::Level::Error, __VA_ARGS__)
