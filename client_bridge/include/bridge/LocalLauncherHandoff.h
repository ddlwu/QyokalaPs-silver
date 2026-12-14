#pragma once
#include "Bridge.h"
#include <vector>

namespace bridge {
// Local-only launch metadata. It contains no official account or ticket data.
class LocalLauncherHandoff final {
    Handle mapping_;
    std::wstring arguments_;
    std::vector<wchar_t> environment_;
public:
    LocalLauncherHandoff(const std::filesystem::path& install, const std::filesystem::path& user_directory);
    LocalLauncherHandoff(const LocalLauncherHandoff&) = delete;
    LocalLauncherHandoff& operator=(const LocalLauncherHandoff&) = delete;
    const std::wstring& Arguments() const noexcept { return arguments_; }
    void* Environment() noexcept { return environment_.data(); }
};
}
