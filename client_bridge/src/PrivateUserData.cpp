#include "bridge/PrivateUserData.h"
#include "bridge/Bridge.h"
#include <algorithm>
#include <stdexcept>

namespace bridge {
namespace {
PrivateUserData routing;
bool Within(std::wstring_view path, std::wstring_view root) {
    return path.size() >= root.size() && Equal(path.substr(0, root.size()), root) &&
        (path.size() == root.size() || path[root.size()] == L'\\');
}
std::wstring Normalize(std::wstring_view path) {
    std::wstring value(path);
    if (value.starts_with(L"\\\\?\\")) value.erase(0, 4);
    std::replace(value.begin(), value.end(), L'/', L'\\');
    return std::filesystem::path(value).lexically_normal().wstring();
}
}
PrivateUserData::PrivateUserData(const std::filesystem::path& install, const std::filesystem::path& user_directory) {
    const auto game_root = std::filesystem::canonical(install);
    const auto user_root = std::filesystem::canonical(user_directory);
    if (Within(Normalize(user_root.wstring()), Normalize(game_root.wstring()))) throw std::runtime_error("Private SDK data directory must be outside the official installation");
    const auto target = user_root / L"Saved" / L"HeSDKGlobal";
    std::filesystem::create_directories(target / L"Data");
    const auto resolved = std::filesystem::canonical(target);
    if (!Within(Normalize(resolved.wstring()), Normalize(user_root.wstring()))) throw std::runtime_error("Private SDK data target resolves outside its user-data directory");
    if (!Within(Normalize(std::filesystem::canonical(target / L"Data").wstring()), Normalize(user_root.wstring()))) throw std::runtime_error("Private SDK Data directory resolves outside its user-data directory");
    source_ = Normalize((game_root / L"SilverPalace" / L"Saved" / L"HeSDKGlobal").wstring());
    destination_ = Normalize(resolved.wstring());
    saved_source_ = Normalize((game_root / L"SilverPalace/Saved").wstring());
    saved_destination_ = Normalize((user_root / L"Saved").wstring());
    cef_log_source_ = Normalize((game_root / L"SilverPalace/Binaries/Win64/debug.log").wstring());
    std::filesystem::create_directories(user_root / L"Saved/Logs");
    std::filesystem::create_directories(user_root / L"Saved/LocalCache");
}
std::wstring PrivateUserData::Resolve(std::wstring_view path) const {
    if (!Enabled() || path.empty() || path.size() > 2048) return {};
    const auto normalized = Normalize(path);
    if (Within(normalized, source_)) return destination_ + normalized.substr(source_.size());
    if (Equal(normalized, cef_log_source_)) return saved_destination_ + L"\\Logs\\cef-debug.log";
    if (Within(normalized, saved_source_) && normalized.size() > saved_source_.size()) {
        const auto relative = std::wstring_view(normalized).substr(saved_source_.size() + 1);
        const auto component = relative.substr(0, relative.find(L'\\'));
        bool owned = false;
        for (const auto directory : {L"Logs", L"Config", L"LocalCache", L"Crashes", L"HeSDKCrashDir", L"SDK_Temp", L"SiteRecorder"}) if (Equal(component, directory)) owned = true;
        if (relative.find(L'\\') == std::wstring_view::npos &&
            (Equal(component, L"SilverPalace_PCD3D_SM6.upipelinecache") || Equal(component, L"SilverPalace_PCD3D_SM6.upipelinecache.jnl"))) owned = true;
        if (component.size() > 9 && Equal(component.substr(0, 9), L"webcache_"))
            owned = std::all_of(component.begin() + 9, component.end(), [](wchar_t character) { return character == L'_' || (character >= L'0' && character <= L'9'); });
        if (owned) return saved_destination_ + normalized.substr(saved_source_.size());
    }
    return {};
}
const PrivateUserData& UserDataRouting() noexcept { return routing; }
void ConfigurePrivateUserData() {
    std::array<wchar_t, 2048> directory{};
    const auto length = GetEnvironmentVariableW(L"QYOKALA_USER_DIRECTORY", directory.data(), static_cast<DWORD>(directory.size()));
    if (!length) return;
    if (length >= directory.size()) throw std::runtime_error("Private user-data environment path exceeds bound");
    const auto install = ModulePath(nullptr).parent_path().parent_path().parent_path().parent_path();
    routing = PrivateUserData(install, directory.data());
    Log("PRIVATE_SDK_DATA_READY", "SDK root, Data and atomic-save temporary files route to a separate user-owned directory; existing account data not copied");
}
}
