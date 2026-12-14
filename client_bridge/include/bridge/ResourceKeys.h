#pragma once
#include <string>
#include <string_view>
#include <vector>

namespace bridge {
struct ResourceKey { std::wstring guid; std::wstring base64; };
std::vector<ResourceKey> ParseResourceKeys(std::string_view text);
}
