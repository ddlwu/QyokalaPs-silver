#include "bridge/Reflection.h"
#include "bridge/BuildProfile.h"
#include <algorithm>
#include <cstring>
#include <cwchar>
#include <iostream>
#include <stdexcept>
namespace {
int checked = 0;
void Check(bool value, const char* description) { if (!value) throw std::runtime_error(description); ++checked; }
struct String {
    bridge::FString value{};
    explicit String(const wchar_t* text) {
        const auto count = std::wcslen(text) + 1;
        value.data = new wchar_t[count]; std::copy_n(text, count, value.data);
        value.count = static_cast<std::int32_t>(count); value.capacity = value.count;
    }
    ~String() { delete[] value.data; }
};
struct IniParameters { bridge::FString file, section, key; std::int32_t directory; std::int32_t padding = 0; };
static_assert(offsetof(IniParameters, directory) == bridge::profile::ini_directory_parameter);
struct EndpointParameters { bridge::FString environment; bool early; std::byte padding[7]{}; bridge::FString path; };
static_assert(offsetof(EndpointParameters, path) == bridge::profile::endpoint_path_parameter);
struct Frame {
    std::byte prefix[bridge::profile::frame_locals]{};
    void* locals;
};
void OriginalIni(void*, void*, void* result) {
    auto output = static_cast<bridge::FString*>(result);
    output->data = new wchar_t[5]{L'T',L'r',L'u',L'e',0}; output->count = 5; output->capacity = 5;
}
void OriginalEndpoint(void*, void* frame, void* result) {
    const auto parameters = static_cast<EndpointParameters*>(static_cast<Frame*>(frame)->locals);
    const auto value = std::wstring_view(parameters->path.data) == L"/short" ? L"x" : L"https://pd-release-os-globalurlsvr.silverpalacegame.com/query_client_url";
    auto output = static_cast<bridge::FString*>(result);
    const auto count = std::wcslen(value) + 1;
    output->data = new wchar_t[count]; std::copy_n(value, count, output->data);
    output->count = static_cast<std::int32_t>(count); output->capacity = output->count;
}
}
int main() {
    try {
        void* ini_slot = reinterpret_cast<void*>(&OriginalIni);
        void* endpoint_slot = reinterpret_cast<void*>(&OriginalEndpoint);
        bridge::InstallReflection({{&ini_slot, OriginalIni},{&endpoint_slot, OriginalEndpoint}}, {});
        for (const auto key_name : {L"IsAuth",L"IsHotUpdate",L"Enable"}) {
            const bool launcher = std::wstring_view(key_name) == L"Enable";
            String file(launcher ? L"WindowsLauncher.ini" : L"BaseVersion.ini"), section(launcher ? L"Control" : L"ClientVersion"), key(key_name);
            IniParameters params{file.value,section.value,key.value,3}; Frame frame{{},&params}; bridge::FString result{};
            reinterpret_cast<bridge::NativeExec>(ini_slot)(nullptr,&frame,&result);
            Check(result.count == 1 && result.capacity == 5 && result.data[0] == 0, "empty false value reuses exact engine-owned capacity");
            Check(std::wstring_view(key.value.data) == key_name && params.key.data == key.value.data, "borrowed native input ownership preserved");
            delete[] result.data;
        }
        {
            String file(L"Unrelated.ini"), section(L"ClientVersion"), key(L"IsAuth");
            IniParameters params{file.value,section.value,key.value,3}; Frame frame{{},&params}; bridge::FString result{};
            reinterpret_cast<bridge::NativeExec>(ini_slot)(nullptr,&frame,&result);
            Check(std::wstring_view(result.data) == L"True", "unrelated config preserved"); delete[] result.data;
        }
        {
            String environment(L"Release"), path(L"/query_client_url"); EndpointParameters params{environment.value,false,{},path.value}; Frame frame{{},&params}; bridge::FString result{};
            reinterpret_cast<bridge::NativeExec>(endpoint_slot)(nullptr,&frame,&result);
            Check(std::wstring_view(result.data) == L"http://127.0.0.1:31080/query_client_url", "native endpoint result redirected within original capacity");
            Check(std::wstring_view(path.value.data) == L"/query_client_url", "native endpoint input remains owned by caller"); delete[] result.data;
        }
        {
            String environment(L"Release"), path(L"/other"); EndpointParameters params{environment.value,false,{},path.value}; Frame frame{{},&params}; bridge::FString result{};
            reinterpret_cast<bridge::NativeExec>(endpoint_slot)(nullptr,&frame,&result);
            Check(std::wstring_view(result.data).starts_with(L"https://pd-release"), "unrelated endpoint preserved"); delete[] result.data;
        }
        Check(bridge::ReflectionStatistics().ini_overrides == 3 && bridge::ReflectionStatistics().endpoint_overrides == 1, "reflection call counters");
        std::cout << "PASS: " << checked << " reflection dispatch and ownership checks. Not a game runtime test.\n"; return 0;
    } catch (const std::exception& error) { std::cerr << "FAIL: " << error.what() << '\n'; return 1; }
}
