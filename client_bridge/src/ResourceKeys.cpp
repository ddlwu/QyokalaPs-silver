#include "bridge/ResourceKeys.h"
#include <algorithm>
#include <set>
#include <stdexcept>
#include <utility>

namespace bridge {
namespace {
int Digit(char c) {
    if (c >= 'A' && c <= 'Z') return c - 'A';
    if (c >= 'a' && c <= 'z') return c - 'a' + 26;
    if (c >= '0' && c <= '9') return c - '0' + 52;
    if (c == '+') return 62;
    if (c == '/') return 63;
    return -1;
}
}
std::vector<ResourceKey> ParseResourceKeys(std::string_view text) {
    if (text.size() > 131072) throw std::runtime_error("Resource key manifest exceeds size bound");
    std::vector<ResourceKey> result;
    std::set<std::wstring> seen;
    while (!text.empty()) {
        const auto end = text.find('\n');
        auto line = text.substr(0, end);
        text = end == std::string_view::npos ? std::string_view{} : text.substr(end + 1);
        if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
        if (line.empty() || line.front() == '#') continue;
        if (result.size() >= 1024 || line.size() != 77 || line[32] != '\t')
            throw std::runtime_error("Resource key manifest row/count is invalid");
        auto guid = std::string(line.substr(0, 32));
        if (guid.find_first_not_of("0123456789abcdefABCDEF") != std::string::npos || guid == std::string(32, '0'))
            throw std::runtime_error("Resource GUID is invalid; the default key stays engine-owned");
        for (auto& c : guid) if (c >= 'a' && c <= 'f') c = static_cast<char>(c - 'a' + 'A');
        const auto key = line.substr(33);
        if (key[43] != '=' || !std::all_of(key.begin(), key.begin() + 43, [](char c) { return Digit(c) >= 0; }) || (Digit(key[42]) & 3))
            throw std::runtime_error("Resource key is not canonical Base64 for 32 bytes");
        ResourceKey entry{std::wstring(guid.begin(), guid.end()), std::wstring(key.begin(), key.end())};
        if (!seen.insert(entry.guid).second) throw std::runtime_error("Duplicate resource GUID");
        result.push_back(std::move(entry));
    }
    if (result.empty()) throw std::runtime_error("Resource key manifest contains no dynamic keys");
    return result;
}
}
