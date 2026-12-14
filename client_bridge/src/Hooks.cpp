#include "bridge/Bridge.h"
#include <MinHook.h>
#include <stdexcept>
#include <utility>

namespace bridge {
namespace {
GetIni original_ini = nullptr;
GetEndpoint original_endpoint = nullptr;
AssignWide assign_wide = nullptr;
Config settings;
Counters counters;
std::atomic<bool> enabled{false};

FString* __fastcall IniHook(FString* result, FString* file, FString* section, FString* key, std::int32_t directory) {
    counters.ini_calls.fetch_add(1, std::memory_order_relaxed);
    std::array<wchar_t, 256> file_copy{}, section_copy{}, key_copy{};
    const auto valid = ReadString(file, file_copy) && ReadString(section, section_copy) && ReadString(key, key_copy);
    const auto replacement = valid && enabled.load(std::memory_order_acquire) ? IniOverride(file_copy.data(), section_copy.data(), key_copy.data(), directory) : nullptr;
    if (!valid) counters.rejected_reads.fetch_add(1, std::memory_order_relaxed);
    // The native implementation consumes all three input FStrings. Never read them after this call.
    auto output = original_ini(result, file, section, key, directory);
    if (valid && directory == 3) { ObserveContentCallbackThread(); TryMountInstalledContent(); }
    std::array<wchar_t, 256> output_copy{};
    if (replacement && output == result && ReadString(output, output_copy)) {
        assign_wide(output, replacement);
        counters.ini_overrides.fetch_add(1, std::memory_order_relaxed);
        try { Log("INI_OVERRIDE", Utf8(file_copy.data()) + "/" + Utf8(section_copy.data()) + "/" + Utf8(key_copy.data())); }
        catch (...) { Log("INI_OVERRIDE", "known local-session config key"); }
    } else if (replacement) {
        counters.rejected_reads.fetch_add(1, std::memory_order_relaxed);
        Log("OVERRIDE_REJECTED", "native INI output string is not valid");
    }
    return output;
}
FString* __fastcall EndpointHook(FString* result, FString* environment, bool early_access, FString* path, bool debug_config) {
    counters.endpoint_calls.fetch_add(1, std::memory_order_relaxed);
    std::array<wchar_t, 256> path_copy{};
    const auto valid = ReadString(path, path_copy);
    const auto replace = valid && Equal(path_copy.data(), L"/query_client_url") && enabled.load(std::memory_order_acquire);
    if (!valid) counters.rejected_reads.fetch_add(1, std::memory_order_relaxed);
    auto output = original_endpoint(result, environment, early_access, path, debug_config);
    std::array<wchar_t, 256> output_copy{};
    if (replace && output == result && ReadString(output, output_copy)) {
        assign_wide(output, settings.endpoint.c_str());
        counters.endpoint_overrides.fetch_add(1, std::memory_order_relaxed);
        Log("ENDPOINT_OVERRIDE", "query_client_url -> loopback");
    } else if (replace) {
        counters.rejected_reads.fetch_add(1, std::memory_order_relaxed);
        Log("OVERRIDE_REJECTED", "native endpoint output string is not valid");
    }
    return output;
}
}
Counters& Statistics() noexcept { return counters; }
void Install(Bindings bindings, Config config) {
    if (!bindings.get_ini || !bindings.get_endpoint || !bindings.assign) throw std::runtime_error("Incomplete native bindings");
    if (original_ini || original_endpoint) throw std::runtime_error("Bridge hook initialization is not repeatable");
    settings = std::move(config); assign_wide = bindings.assign;
    const auto init = MH_Initialize();
    if (init != MH_OK && init != MH_ERROR_ALREADY_INITIALIZED) throw std::runtime_error("MinHook init failed: " + std::to_string(init));
    LPVOID first = nullptr, second = nullptr;
    if (const auto status = MH_CreateHook(reinterpret_cast<LPVOID>(bindings.get_ini), reinterpret_cast<LPVOID>(&IniHook), &first); status != MH_OK) {
        if (init == MH_OK) MH_Uninitialize();
        throw std::runtime_error("INI hook creation failed: " + std::to_string(status));
    }
    original_ini = reinterpret_cast<GetIni>(first);
    if (const auto status = MH_CreateHook(reinterpret_cast<LPVOID>(bindings.get_endpoint), reinterpret_cast<LPVOID>(&EndpointHook), &second); status != MH_OK) {
        MH_RemoveHook(reinterpret_cast<LPVOID>(bindings.get_ini));
        if (init == MH_OK) MH_Uninitialize();
        original_ini = nullptr;
        throw std::runtime_error("Endpoint hook creation failed: " + std::to_string(status));
    }
    original_endpoint = reinterpret_cast<GetEndpoint>(second);
    const auto queue_first = MH_QueueEnableHook(reinterpret_cast<LPVOID>(bindings.get_ini));
    const auto queue_second = MH_QueueEnableHook(reinterpret_cast<LPVOID>(bindings.get_endpoint));
    enabled.store(true, std::memory_order_release);
    const auto applied = queue_first == MH_OK && queue_second == MH_OK ? MH_ApplyQueued() : MH_UNKNOWN;
    if (applied != MH_OK) {
        enabled.store(false, std::memory_order_release);
        const auto rollback_first = MH_DisableHook(reinterpret_cast<LPVOID>(bindings.get_ini));
        const auto rollback_second = MH_DisableHook(reinterpret_cast<LPVOID>(bindings.get_endpoint));
        Log("HOOK_ROLLBACK", std::to_string(rollback_first) + "," + std::to_string(rollback_second));
        // Trampolines may have been published. Keep them and the DLL resident until process exit.
        throw std::runtime_error("Hook transaction failed; module retained, restart game");
    }
    Log("HOOKS_INSTALLED", "two configuration functions; module retained until process exit");
}
}
