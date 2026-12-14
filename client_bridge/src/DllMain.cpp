#include "bridge/Bridge.h"
#include "bridge/BuildProfile.h"
#include "bridge/Reflection.h"
#include "bridge/PrivateUserData.h"
#include <exception>
#include <stdexcept>
#include <sstream>
#include <iomanip>

namespace {
HMODULE self_module = nullptr;
std::atomic<bridge::State> state{bridge::State::loading};
std::atomic<bool> stopping{false};
std::atomic<bool> start_once{false};
void Signal(const wchar_t* suffix) {
    const auto name = std::wstring(L"Local\\QyokalaBridge-") + suffix + L"-" + std::to_wstring(GetCurrentProcessId());
    bridge::Handle event(OpenEventW(EVENT_MODIFY_STATE, FALSE, name.c_str()));
    if (event) SetEvent(event.get());
}
DWORD WINAPI Initialize(void*) {
    try {
        bridge::OpenLog();
        bridge::Log("BOOTSTRAP_LOADING", "runtime test required; no disk payload changes");
        const auto executable = bridge::ModulePath(nullptr);
        bridge::VerifyClient(executable);
        bridge::ConfigurePrivateUserData();
        bridge::InstallBootstrapTrace();
        const auto config = bridge::ReadConfig(bridge::ModulePath(self_module).parent_path() / L"Qyokala.ClientBridge.ini");
        bridge::ConfigureInstalledContent(bridge::ModulePath(self_module).parent_path() / L"Qyokala.InstalledContent.tsv");
        auto image = GetModuleHandleW(nullptr);
        bridge::Log("MAIN_IMAGE_OBSERVED", std::to_string(reinterpret_cast<std::uintptr_t>(image)));
        for (const auto& function : {bridge::profile::get_ini, bridge::profile::get_endpoint, bridge::profile::assign_wide, bridge::profile::config_string}) {
            std::array<std::uint8_t, 24> actual{};
            const auto valid = bridge::ReadMemory(reinterpret_cast<void*>(reinterpret_cast<std::uintptr_t>(image) + function.rva), actual.data(), actual.size());
            std::ostringstream detail;
            detail << "rva=0x" << std::hex << function.rva << ",read=" << valid << ",match=" << (actual == function.prefix) << ",actual=";
            for (const auto byte : actual) detail << std::setw(2) << std::setfill('0') << static_cast<unsigned>(byte);
            bridge::Log("NATIVE_PREFIX_OBSERVED", detail.str());
        }
        bridge::Bindings native{};
        bridge::ReflectionBindings reflected{};
        enum class Mode { none, native, reflection };
        Mode mode = Mode::none;
        const auto started = GetTickCount64();
        std::string native_reason, reflection_reason;
        std::uint64_t last_wait_log = 0;
        bool wait_logged = false;
        for (;;) {
            const auto current_image = GetModuleHandleW(nullptr);
            if (current_image != image) { image = current_image; bridge::Log("MAIN_IMAGE_CHANGED", std::to_string(reinterpret_cast<std::uintptr_t>(image))); }
            try { native = bridge::Resolve(image); mode = Mode::native; break; }
            catch (const std::exception& error) { native_reason = error.what(); }
            try { reflected = bridge::FindReflectionBindings(image); mode = Mode::reflection; break; }
            catch (const std::exception& error) { reflection_reason = error.what(); }
            const auto elapsed = GetTickCount64() - started;
            if (!wait_logged || elapsed - last_wait_log >= 5000) {
                bridge::Log("WAITING_NATIVE_BINDINGS", "native=" + native_reason + "; reflection=" + reflection_reason);
                last_wait_log = elapsed;
                wait_logged = true;
            }
            if (elapsed >= 120000) throw std::runtime_error("No validated native or reflection bindings within two minutes");
            Sleep(10);
        }
        HMODULE pinned = nullptr;
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCWSTR>(&Initialize), &pinned)) throw std::runtime_error("Cannot retain bridge module");
        if (mode == Mode::native) bridge::Install(native, config);
        else if (mode == Mode::reflection) bridge::InstallReflection(reflected, config);
        else throw std::runtime_error("No validated hook mode");
        bridge::InstallInstalledContentTick();
        state.store(bridge::State::hooks_ready, std::memory_order_release);
        Signal(L"Ready");
        while (!stopping.load(std::memory_order_acquire)) {
            bridge::PollBootstrapTrace();
            const auto& counters = mode == Mode::native ? bridge::Statistics() : bridge::ReflectionStatistics();
        bridge::Log("BRIDGE_COUNTERS", "ini_calls=" + std::to_string(counters.ini_calls.load()) + ",ini_overrides=" + std::to_string(counters.ini_overrides.load()) + ",endpoint_calls=" + std::to_string(counters.endpoint_calls.load()) + ",endpoint_overrides=" + std::to_string(counters.endpoint_overrides.load()) + ",rejected_reads=" + std::to_string(counters.rejected_reads.load()));
            Sleep(5000);
        }
    } catch (const std::exception& error) {
        bridge::Log("BOOTSTRAP_REJECTED", error.what());
        state.store(bridge::State::rejected, std::memory_order_release);
        Signal(L"Failed");
    } catch (...) {
        bridge::Log("BOOTSTRAP_REJECTED", "unknown initialization failure");
        state.store(bridge::State::rejected, std::memory_order_release);
        Signal(L"Failed");
    }
    return 0;
}
}
extern "C" __declspec(dllexport) std::uint32_t QyokalaBridgeState() noexcept { return static_cast<std::uint32_t>(state.load(std::memory_order_acquire)); }
extern "C" __declspec(dllexport) DWORD WINAPI QyokalaBridgeStart(void*) noexcept {
    if (start_once.exchange(true, std::memory_order_acq_rel)) return ERROR_ALREADY_EXISTS;
    return Initialize(nullptr);
}
BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        self_module = instance;
        DisableThreadLibraryCalls(instance);
    } else if (reason == DLL_PROCESS_DETACH) stopping.store(true, std::memory_order_release);
    return TRUE;
}
