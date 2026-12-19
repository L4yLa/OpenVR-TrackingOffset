#pragma once

#include <string>

namespace oto {
std::string WideToUtf8(const std::wstring& w);

std::wstring GetDataDirectory();

} // namespace oto
