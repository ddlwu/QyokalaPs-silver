#include "bridge/LocalLauncherHandoff.h"
#include "bridge/BuildProfile.h"
#include <bcrypt.h>
#include <wincrypt.h>
#include <algorithm>
#include <chrono>
#include <cstring>
#include <cwchar>
#include <stdexcept>
#include <string>
#include <vector>

namespace bridge {
namespace {
struct Algorithm {
    BCRYPT_ALG_HANDLE value = nullptr;
    ~Algorithm() { if (value) BCryptCloseAlgorithmProvider(value, 0); }
};
struct Key {
    BCRYPT_KEY_HANDLE value = nullptr;
    ~Key() { if (value) BCryptDestroyKey(value); }
};
std::wstring Encrypt(std::string_view input) {
    if (input.size() > 1536) throw std::runtime_error("Local launcher handoff exceeds size bound");
    Algorithm algorithm;
    if (BCryptOpenAlgorithmProvider(&algorithm.value, BCRYPT_AES_ALGORITHM, nullptr, 0) < 0 ||
        BCryptSetProperty(algorithm.value, BCRYPT_CHAINING_MODE, reinterpret_cast<PUCHAR>(const_cast<wchar_t*>(BCRYPT_CHAIN_MODE_CBC)), sizeof(BCRYPT_CHAIN_MODE_CBC), 0) < 0)
        throw std::runtime_error("Cannot initialize launcher handoff AES");
    ULONG object_size = 0, returned = 0;
    if (BCryptGetProperty(algorithm.value, BCRYPT_OBJECT_LENGTH, reinterpret_cast<PUCHAR>(&object_size), sizeof(object_size), &returned, 0) < 0 || returned != sizeof(object_size) || object_size > 65536)
        throw std::runtime_error("Invalid launcher handoff AES key-object extent");
    std::vector<UCHAR> object(object_size); auto secret = profile::launcher_handoff_key;
    Key key;
    if (BCryptGenerateSymmetricKey(algorithm.value, &key.value, object.data(), object_size, secret.data(), static_cast<ULONG>(secret.size()), 0) < 0)
        throw std::runtime_error("Cannot create launcher handoff AES key");
    auto iv = profile::launcher_handoff_iv; ULONG size = 0;
    auto data = reinterpret_cast<PUCHAR>(const_cast<char*>(input.data()));
    if (BCryptEncrypt(key.value, data, static_cast<ULONG>(input.size()), nullptr, iv.data(), static_cast<ULONG>(iv.size()), nullptr, 0, &size, BCRYPT_BLOCK_PADDING) < 0 || size > 2048)
        throw std::runtime_error("Cannot size launcher handoff ciphertext");
    std::vector<UCHAR> encrypted(size); iv = profile::launcher_handoff_iv;
    if (BCryptEncrypt(key.value, data, static_cast<ULONG>(input.size()), nullptr, iv.data(), static_cast<ULONG>(iv.size()), encrypted.data(), size, &returned, BCRYPT_BLOCK_PADDING) < 0 || returned != size)
        throw std::runtime_error("Cannot encrypt local launcher handoff");
    DWORD characters = 0;
    if (!CryptBinaryToStringW(encrypted.data(), size, CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF, nullptr, &characters) || characters > 4096)
        throw std::runtime_error("Cannot size local launcher handoff Base64");
    std::wstring output(characters, L'\0');
    if (!CryptBinaryToStringW(encrypted.data(), size, CRYPT_STRING_BASE64 | CRYPT_STRING_NOCRLF, output.data(), &characters))
        throw std::runtime_error("Cannot encode local launcher handoff Base64");
    output.resize(std::wcslen(output.c_str())); return output;
}
std::string JsonString(std::string_view value) {
    std::string result = "\"";
    for (const auto character : value) {
        const auto byte = static_cast<unsigned char>(character);
        if (byte < 32) throw std::runtime_error("Control character in local launcher metadata");
        if (character == '\\' || character == '"') result.push_back('\\');
        result.push_back(character);
    }
    result.push_back('"'); return result;
}
std::filesystem::path FindLauncherDirectory(const std::filesystem::path& install) {
    std::vector<std::filesystem::path> matches; unsigned examined = 0;
    for (const auto& item : std::filesystem::directory_iterator(install.parent_path())) {
        if (++examined > 256) throw std::runtime_error("Launcher directory count exceeds bound");
        if (!item.is_directory()) continue;
        const auto executable = item.path() / L"SilverPalaceLauncherGlobal.exe";
        if (!std::filesystem::is_regular_file(executable) || !std::filesystem::is_regular_file(item.path() / L"launcher_ipc.dll")) continue;
        if (HashFile(executable) == profile::launcher_ui_sha256) matches.push_back(std::filesystem::canonical(item.path()));
    }
    if (matches.size() != 1) throw std::runtime_error("Cannot identify the matching installed launcher SDK directory");
    return matches.front();
}
}
LocalLauncherHandoff::LocalLauncherHandoff(const std::filesystem::path& install, const std::filesystem::path& user_directory) {
    const auto launcher = FindLauncherDirectory(install);
    const auto paks = install / L"SDKGamedata" / L"Paks";
    if (!std::filesystem::is_directory(install / L"SDKGamedata")) throw std::runtime_error("Installed SDK data root is missing");
    std::array<UCHAR, 16> random{};
    if (BCryptGenRandom(nullptr, random.data(), static_cast<ULONG>(random.size()), BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0) throw std::runtime_error("Cannot allocate a unique local launch mapping");
    constexpr wchar_t digits[] = L"0123456789abcdef"; std::wstring identifier;
    for (const auto byte : random) { identifier.push_back(digits[byte >> 4]); identifier.push_back(digits[byte & 15]); }
    const auto name = L"SilverPalace_" + identifier;
    const auto seconds = std::chrono::duration_cast<std::chrono::seconds>(std::chrono::system_clock::now().time_since_epoch()).count();
    const auto metadata = std::string("{\"DeviceUDID\":") + JsonString(Utf8(identifier)) + ",\"InstallDir\":" + JsonString(Utf8(paks.wstring())) +
        ",\"SubPlatform\":\"Windows\",\"Ticket\":\"qyokala-local\",\"Timestamp\":" + std::to_string(seconds) +
        ",\"TrackId\":\"\",\"account\":\"qyokala-local\",\"env\":\"official_global_release\"}";
    const auto encrypted = Encrypt(metadata); const auto bytes = Utf8(encrypted);
    if (bytes.size() >= 2048) throw std::runtime_error("Local handoff mapping would be truncated");
    mapping_ = Handle(CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 2048, name.c_str()));
    if (!mapping_ || GetLastError() == ERROR_ALREADY_EXISTS) throw std::runtime_error("Local handoff mapping identity collision");
    auto view = MapViewOfFile(mapping_.get(), FILE_MAP_WRITE, 0, 0, 2048);
    if (!view) throw std::runtime_error("Cannot map local launcher metadata");
    std::memcpy(view, bytes.data(), bytes.size());
    UnmapViewOfFile(view);
    arguments_ = L" -Ticket=" + Encrypt("qyokala-local") + L" -InstallDir=\"" + paks.wstring() + L"\" -Key=" + Encrypt(Utf8(name)) + L" -ClickId=";
    auto block = GetEnvironmentStringsW();
    if (!block) throw std::runtime_error("Cannot read child environment");
    std::vector<std::wstring> entries;
    for (auto cursor = block; *cursor; cursor += std::wcslen(cursor) + 1) {
        std::wstring entry(cursor);
        if (entry.size() < 19 || !Equal(entry.substr(0, 19), L"HESDK_LAUNCHER_DIR=")) entries.push_back(std::move(entry));
    }
    FreeEnvironmentStringsW(block);
    entries.push_back(L"HESDK_LAUNCHER_DIR=" + launcher.wstring());
    entries.push_back(L"QYOKALA_BOOTSTRAP_TRACE=1");
    entries.push_back(L"QYOKALA_USER_DIRECTORY=" + user_directory.wstring());
    std::sort(entries.begin(), entries.end());
    for (const auto& entry : entries) { environment_.insert(environment_.end(), entry.begin(), entry.end()); environment_.push_back(0); }
    environment_.push_back(0);
    Log("LOCAL_LAUNCH_HANDOFF_READY", "new local metadata mapping; official account and ticket data not read");
}
}
