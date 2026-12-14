#pragma once
#include <windows.h>
#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <string>
#include <string_view>
#include <utility>

namespace bridge {
struct FString { wchar_t* data; std::int32_t count; std::int32_t capacity; };
static_assert(sizeof(FString) == 16 && offsetof(FString, count) == 8 && sizeof(wchar_t) == 2);
using GetIni = FString* (__fastcall*)(FString*, FString*, FString*, FString*, std::int32_t);
using GetEndpoint = FString* (__fastcall*)(FString*, FString*, bool, FString*, bool);
using AssignWide = FString* (__fastcall*)(FString*, const wchar_t*);
struct Bindings { GetIni get_ini; GetEndpoint get_endpoint; AssignWide assign; };
struct Config { std::uint16_t http_port = 31080; std::wstring endpoint = L"http://127.0.0.1:31080/query_client_url"; };
struct Counters { std::atomic<std::uint64_t> ini_calls{0}, ini_overrides{0}, endpoint_calls{0}, endpoint_overrides{0}, rejected_reads{0}; };
enum class State : std::uint32_t { loading = 0, rejected = 1, hooks_ready = 2 };

class Handle {
    HANDLE handle_ = nullptr;
public:
    explicit Handle(HANDLE value = nullptr) noexcept : handle_(value) {}
    ~Handle() { if (handle_ && handle_ != INVALID_HANDLE_VALUE) CloseHandle(handle_); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
    Handle(Handle&& other) noexcept : handle_(std::exchange(other.handle_, nullptr)) {}
    Handle& operator=(Handle&& other) noexcept {
        if (this != &other) {
            if (handle_ && handle_ != INVALID_HANDLE_VALUE) CloseHandle(handle_);
            handle_ = std::exchange(other.handle_, nullptr);
        }
        return *this;
    }
    HANDLE get() const noexcept { return handle_; }
    explicit operator bool() const noexcept { return handle_ && handle_ != INVALID_HANDLE_VALUE; }
};

std::filesystem::path ModulePath(HMODULE module);
std::string Utf8(std::wstring_view value);
std::string HashFile(const std::filesystem::path& path);
bool ReadMemory(const void* source, void* destination, std::size_t bytes) noexcept;
bool ReadString(const FString* source, std::array<wchar_t, 256>& output) noexcept;
bool Equal(std::wstring_view a, std::wstring_view b) noexcept;
const wchar_t* IniOverride(std::wstring_view file, std::wstring_view section, std::wstring_view key, std::int32_t directory) noexcept;
Config ReadConfig(const std::filesystem::path& ini);
void OpenLog();
void InstallBootstrapTrace();
void PollBootstrapTrace() noexcept;
void Log(std::string_view event, std::string_view detail = {}) noexcept;
std::filesystem::path LogDirectory();
void VerifyClient(const std::filesystem::path& executable);
Bindings Resolve(HMODULE module);
void Install(Bindings bindings, Config config);
Counters& Statistics() noexcept;
void ConfigureInstalledContent(const std::filesystem::path& manifest);
void TryMountInstalledContent() noexcept;
void InstallInstalledContentTick();
void ObserveContentCallbackThread() noexcept;
}
