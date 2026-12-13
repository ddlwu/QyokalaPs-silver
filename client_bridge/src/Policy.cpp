#include "bridge/Bridge.h"
#include <cwctype>
#include <stdexcept>

namespace bridge {
bool Equal(std::wstring_view a, std::wstring_view b) noexcept {
    if (a.size() != b.size()) return false;
    for (std::size_t i = 0; i < a.size(); ++i) if (std::towlower(a[i]) != std::towlower(b[i])) return false;
    return true;
}
const wchar_t* IniOverride(std::wstring_view file, std::wstring_view section, std::wstring_view key, std::int32_t directory) noexcept {
    if (directory != 3) return nullptr;
    if (Equal(file, L"BaseVersion.ini") && Equal(section, L"ClientVersion") && (Equal(key, L"IsHotUpdate") || Equal(key, L"IsAuth"))) return L"False";
    if (Equal(file, L"WindowsLauncher.ini") && Equal(section, L"Control") && Equal(key, L"Enable")) return L"False";
    return nullptr;
}
Config ReadConfig(const std::filesystem::path& ini) {
    const auto port = GetPrivateProfileIntW(L"LocalServer", L"HttpPort", 31080, ini.c_str());
    if (port < 1 || port > 65535) throw std::runtime_error("Invalid local HTTP port");
    Config result;
    result.http_port = static_cast<std::uint16_t>(port);
    result.endpoint = L"http://127.0.0.1:" + std::to_wstring(port) + L"/query_client_url";
    return result;
}
}
