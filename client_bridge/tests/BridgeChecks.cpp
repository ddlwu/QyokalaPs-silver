#include "bridge/Bridge.h"
#include "bridge/BuildProfile.h"
#include <algorithm>
#include <cstring>
#include <cwchar>
#include <fstream>
#include <iostream>
#include <stdexcept>

namespace {
int checks = 0;
void Check(bool condition, const char* message) { if (!condition) throw std::runtime_error(message); ++checks; }
bridge::FString* __fastcall Assign(bridge::FString* output, const wchar_t* value) {
    delete[] output->data;
    const auto length = std::wcslen(value) + 1;
    output->data = new wchar_t[length];
    std::copy_n(value, length, output->data);
    output->count = static_cast<std::int32_t>(length); output->capacity = output->count;
    return output;
}
struct String {
    bridge::FString value{};
    explicit String(const wchar_t* text) { Assign(&value, text); }
    ~String() { delete[] value.data; }
};
__declspec(noinline) bridge::FString* __fastcall Ini(bridge::FString* result, bridge::FString* file, bridge::FString* section, bridge::FString* key, std::int32_t directory) {
    // Synthetic ownership model: all argument buffers are consumed before returning.
    Assign(file, L"consumed-file"); Assign(section, L"consumed-section"); Assign(key, L"consumed-key");
    *result = {};
    return Assign(result, directory == 3 ? L"True" : L"other-directory");
}
__declspec(noinline) bridge::FString* __fastcall Endpoint(bridge::FString* result, bridge::FString* environment, bool early_access, bridge::FString* path, bool debug_config) {
    Assign(environment, early_access ? L"consumed-early" : L"consumed-release"); Assign(path, L"consumed-path");
    *result = {};
    return Assign(result, debug_config ? L"original-debug-url" : L"original-url");
}
}
int wmain(int argc, wchar_t** argv) {
    try {
        Check(bridge::IniOverride(L"BaseVersion.ini", L"ClientVersion", L"IsAuth", 3) != nullptr, "known config rule");
        Check(bridge::IniOverride(L"SomeOther.ini", L"ClientVersion", L"IsAuth", 3) == nullptr, "unrelated filename preserved");
        Check(bridge::IniOverride(L"BaseVersion.ini", L"OtherSection", L"IsAuth", 3) == nullptr, "unrelated section preserved");
        Check(bridge::IniOverride(L"BaseVersion.ini", L"ClientVersion", L"IsAuth", 2) == nullptr, "other directory enum preserved");
        bridge::FString invalid{nullptr, 100000, 100000}; std::array<wchar_t, 256> buffer{};
        Check(!bridge::ReadString(&invalid, buffer), "oversized native string rejected");
        invalid = {reinterpret_cast<wchar_t*>(1), 8, 8};
        Check(!bridge::ReadString(&invalid, buffer), "unreadable native buffer rejected");
        bridge::Install({Ini, Endpoint, Assign}, {});
        auto ini = &Ini;
        for (const auto key : {L"IsAuth", L"IsHotUpdate"}) {
            String file(L"BaseVersion.ini"), section(L"ClientVersion"), name(key); bridge::FString result{};
            Check(ini(&result, &file.value, &section.value, &name.value, 3) == &result, "native return convention");
            Check(std::wstring_view(result.data) == L"False", "override survives consumed argument buffers");
            delete[] result.data;
        }
        {
            String file(L"Other.ini"), section(L"ClientVersion"), key(L"IsAuth"); bridge::FString result{};
            ini(&result, &file.value, &section.value, &key.value, 3);
            Check(std::wstring_view(result.data) == L"True", "unrelated native result passes through"); delete[] result.data;
        }
        auto endpoint = &Endpoint;
        {
            String environment(L"Release"), path(L"/query_client_url"); bridge::FString result{};
            endpoint(&result, &environment.value, false, &path.value, false);
            Check(std::wstring_view(result.data) == L"http://127.0.0.1:31280/query_client_url", "endpoint override after native input consumption"); delete[] result.data;
        }
        {
            String environment(L"Release"), path(L"/other-route"); bridge::FString result{};
            endpoint(&result, &environment.value, false, &path.value, false);
            Check(std::wstring_view(result.data) == L"original-url", "other endpoint preserved"); delete[] result.data;
        }
        Check(bridge::Statistics().ini_overrides.load() == 2 && bridge::Statistics().endpoint_overrides.load() == 1, "runtime hook counters");
        if (argc == 3 && std::wstring_view(argv[1]) == L"--snapshot") {
            std::ifstream image(std::filesystem::path(argv[2]), std::ios::binary);
            Check(static_cast<bool>(image), "snapshot opened");
            for (const auto function : {bridge::profile::get_ini, bridge::profile::get_endpoint, bridge::profile::assign_wide}) {
                image.seekg(function.rva); std::array<std::uint8_t, 24> bytes{};
                image.read(reinterpret_cast<char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
                Check(image.gcount() == static_cast<std::streamsize>(bytes.size()) && bytes == function.prefix, "profile prefix matches saved runtime image");
            }
        }
        std::cout << "PASS: " << checks << " synthetic/native-ownership checks. This is not a game runtime test.\n"; return 0;
    } catch (const std::exception& error) { std::cerr << "FAIL: " << error.what() << '\n'; return 1; }
}
