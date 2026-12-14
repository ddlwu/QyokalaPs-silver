#pragma once
#include <filesystem>
#include <string>
#include <string_view>

namespace bridge {
class PrivateUserData final {
    std::wstring source_;
    std::wstring destination_;
    std::wstring saved_source_, saved_destination_, cef_log_source_;
public:
    PrivateUserData() = default;
    PrivateUserData(const std::filesystem::path& install, const std::filesystem::path& user_directory);
    std::wstring Resolve(std::wstring_view path) const;
    bool Enabled() const noexcept { return !source_.empty(); }
};
void ConfigurePrivateUserData();
const PrivateUserData& UserDataRouting() noexcept;
}
