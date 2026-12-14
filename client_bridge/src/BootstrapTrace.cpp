#include "bridge/Bridge.h"
#include "bridge/PrivateUserData.h"
#include "bridge/BuildProfile.h"
#include <MinHook.h>
#include <algorithm>
#include <cctype>
#include <sstream>
#include <stdexcept>

namespace bridge {
namespace {
using CreateFile = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using ExitProcess = void(WINAPI*)(UINT);
using Terminate = LONG(NTAPI*)(HANDLE, LONG);
CreateFile original_file = nullptr;
ExitProcess original_exit = nullptr;
Terminate original_terminate = nullptr;
decltype(&GetFileAttributesW) original_attributes = nullptr;
decltype(&GetFileAttributesExW) original_attributes_ex = nullptr;
decltype(&CreateDirectoryW) original_directory = nullptr;
decltype(&DeleteFileW) original_delete = nullptr;
decltype(&MoveFileExW) original_move = nullptr;
decltype(&CreateThread) original_thread = nullptr;
std::atomic<unsigned> file_failures{0};
std::atomic<unsigned> important_failures{0};
std::atomic<unsigned> data_redirects{0};
std::atomic<unsigned> image_threads{0};
thread_local bool tracing = false;
struct ExceptionObservation { DWORD code = 0, thread = 0; std::uintptr_t instruction = 0, address = 0, access = 0; };
std::array<ExceptionObservation, 16> exceptions{};
std::array<std::array<wchar_t, 1024>, 8> debug_messages{};
volatile LONG exception_lock = 0;
unsigned exception_next = 0;
unsigned debug_next = 0;
void CopyDebugMessage(const EXCEPTION_RECORD* record, wchar_t* output) noexcept {
    if (record->NumberParameters < 2) return;
    const auto count = (std::min)(static_cast<std::size_t>(record->ExceptionInformation[0]), std::size_t{1023});
    __try {
        if (record->ExceptionCode == 0x4001000a) {
            const auto input = reinterpret_cast<const wchar_t*>(record->ExceptionInformation[1]);
            for (std::size_t index = 0; index < count && input[index]; ++index) output[index] = input[index];
        } else {
            const auto input = reinterpret_cast<const unsigned char*>(record->ExceptionInformation[1]);
            for (std::size_t index = 0; index < count && input[index]; ++index) output[index] = input[index];
        }
    } __except(EXCEPTION_EXECUTE_HANDLER) { output[0] = 0; }
}
LONG CALLBACK ObserveException(EXCEPTION_POINTERS* pointers) noexcept {
    if (pointers && pointers->ExceptionRecord && pointers->ContextRecord &&
        pointers->ExceptionRecord->ExceptionCode != 0xe06d7363 &&
        InterlockedCompareExchange(&exception_lock, 1, 0) == 0) {
        const auto record = pointers->ExceptionRecord;
        if (record->ExceptionCode == 0x40010006 || record->ExceptionCode == 0x4001000a) {
            auto& message = debug_messages[debug_next++ % debug_messages.size()]; message.fill(0);
            CopyDebugMessage(record, message.data());
        } else if (record->ExceptionCode != 0x406d1388) {
            auto& observation = exceptions[exception_next++ % exceptions.size()];
            observation = {record->ExceptionCode, GetCurrentThreadId(), static_cast<std::uintptr_t>(pointers->ContextRecord->Rip), 0, 0};
            if (record->NumberParameters >= 2) { observation.access = record->ExceptionInformation[0]; observation.address = record->ExceptionInformation[1]; }
        }
        InterlockedExchange(&exception_lock, 0);
    }
    return EXCEPTION_CONTINUE_SEARCH;
}
void LogExceptions() noexcept {
    std::array<ExceptionObservation, 16> snapshot{};
    std::array<std::array<wchar_t, 1024>, 8> messages{};
    if (InterlockedCompareExchange(&exception_lock, 1, 0) != 0) return;
    snapshot = exceptions;
    messages = debug_messages;
    exceptions.fill({});
    for (auto& message : debug_messages) message.fill(0);
    InterlockedExchange(&exception_lock, 0);
    for (const auto& item : snapshot) if (item.code) {
        try {
            std::ostringstream detail;
            detail << "code=0x" << std::hex << item.code << ",instruction=0x" << item.instruction << ",address=0x" << item.address << ",access=" << item.access << ",thread=" << std::dec << item.thread;
            MEMORY_BASIC_INFORMATION region{};
            if (VirtualQuery(reinterpret_cast<void*>(item.instruction), &region, sizeof(region))) {
                detail << ",allocation=0x" << std::hex << reinterpret_cast<std::uintptr_t>(region.AllocationBase) << ",rva=0x" << item.instruction - reinterpret_cast<std::uintptr_t>(region.AllocationBase);
                std::array<wchar_t, 32768> module{};
                if (GetModuleFileNameW(reinterpret_cast<HMODULE>(region.AllocationBase), module.data(), static_cast<DWORD>(module.size()))) detail << ",module=" << Utf8(std::filesystem::path(module.data()).filename().wstring());
            }
            Log("BOOTSTRAP_EXCEPTION_OBSERVED", detail.str());
        } catch (...) { }
    }
    for (const auto& message : messages) if (message[0]) {
        try {
            auto value = Utf8(message.data()), lower = value;
            std::transform(lower.begin(), lower.end(), lower.begin(), [](unsigned char character) { return static_cast<char>(std::tolower(character)); });
            bool sensitive = false;
            for (const auto word : {"token", "ticket", "password", "authorization", "cookie", "account", "secret", "privatekey"}) if (lower.find(word) != std::string::npos) sensitive = true;
            Log("BOOTSTRAP_DEBUG_MESSAGE", sensitive ? "sensitive debug text omitted" : value);
        } catch (...) { }
    }
}

std::string Stack() {
    std::array<void*, 16> frames{};
    const auto count = CaptureStackBackTrace(1, static_cast<DWORD>(frames.size()), frames.data(), nullptr);
    std::ostringstream output;
    for (unsigned index = 0; index < count; ++index) {
        MEMORY_BASIC_INFORMATION region{};
        if (!VirtualQuery(frames[index], &region, sizeof(region))) continue;
        std::array<wchar_t, 32768> path{};
        const auto module = reinterpret_cast<HMODULE>(region.AllocationBase);
        const auto length = GetModuleFileNameW(module, path.data(), static_cast<DWORD>(path.size()));
        output << ";";
        if (length && length < path.size()) output << Utf8(std::filesystem::path(path.data()).filename().wstring());
        else output << "unknown";
        output << "+0x" << std::hex << (reinterpret_cast<std::uintptr_t>(frames[index]) - reinterpret_cast<std::uintptr_t>(region.AllocationBase));
    }
    return output.str();
}
bool ReadPath(const wchar_t* path, wchar_t* output) noexcept {
    if (!path) return false;
    __try {
        for (unsigned index = 0; index < 2048; ++index) {
            output[index] = path[index];
            if (!output[index]) return true;
        }
    } __except(EXCEPTION_EXECUTE_HANDLER) { }
    return false;
}
std::wstring CopyPath(const wchar_t* path) {
    std::array<wchar_t, 2048> buffer{};
    return ReadPath(path, buffer.data()) ? std::wstring(buffer.data()) : L"<unreadable-or-overlong>";
}
std::wstring Redirect(const wchar_t* path) {
    if (!UserDataRouting().Enabled()) return {};
    return UserDataRouting().Resolve(CopyPath(path));
}
HANDLE WINAPI FileHook(LPCWSTR path, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD creation, DWORD flags, HANDLE template_file) {
    const auto incoming_error = GetLastError();
    std::wstring redirected;
    try { redirected = Redirect(path); }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return INVALID_HANDLE_VALUE; }
    SetLastError(incoming_error);
    const auto result = original_file(redirected.empty() ? path : redirected.c_str(), access, share, security, creation, flags, template_file);
    const auto error = GetLastError();
    const auto important = error != ERROR_FILE_NOT_FOUND && error != ERROR_PATH_NOT_FOUND || (access & (GENERIC_WRITE | FILE_WRITE_DATA | FILE_APPEND_DATA | DELETE)) || creation != OPEN_EXISTING;
    const auto capture_failure = result == INVALID_HANDLE_VALUE && !tracing && (important ? important_failures.fetch_add(1, std::memory_order_relaxed) < 512 : file_failures.fetch_add(1, std::memory_order_relaxed) < 128);
    if (capture_failure) {
        tracing = true;
        try { Log("BOOTSTRAP_FILE_FAILURE", "error=" + std::to_string(error) + ",access=" + std::to_string(access) + ",creation=" + std::to_string(creation) + ",path=" + Utf8(CopyPath(path)) + Stack()); }
        catch (...) { Log("BOOTSTRAP_FILE_FAILURE", "diagnostic formatting failed"); }
        tracing = false;
    }
    if (!redirected.empty() && !tracing && data_redirects.fetch_add(1, std::memory_order_relaxed) < 64) {
        tracing = true;
        try { Log("PRIVATE_SDK_FILE_OPEN", "success=" + std::to_string(result != INVALID_HANDLE_VALUE) + ",error=" + std::to_string(error) + ",file=" + Utf8(std::filesystem::path(redirected).filename().wstring())); } catch (...) { }
        tracing = false;
    }
    SetLastError(error);
    return result;
}
DWORD WINAPI AttributesHook(LPCWSTR path) {
    const auto error = GetLastError();
    try { const auto target = Redirect(path); SetLastError(error); return original_attributes(target.empty() ? path : target.c_str()); }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return INVALID_FILE_ATTRIBUTES; }
}
BOOL WINAPI AttributesExHook(LPCWSTR path, GET_FILEEX_INFO_LEVELS level, LPVOID information) {
    const auto error = GetLastError();
    try { const auto target = Redirect(path); SetLastError(error); return original_attributes_ex(target.empty() ? path : target.c_str(), level, information); }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return FALSE; }
}
BOOL WINAPI DirectoryHook(LPCWSTR path, LPSECURITY_ATTRIBUTES security) {
    const auto error = GetLastError();
    try { const auto target = Redirect(path); SetLastError(error); return original_directory(target.empty() ? path : target.c_str(), security); }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return FALSE; }
}
BOOL WINAPI DeleteHook(LPCWSTR path) {
    const auto error = GetLastError();
    try { const auto target = Redirect(path); SetLastError(error); return original_delete(target.empty() ? path : target.c_str()); }
    catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return FALSE; }
}
BOOL WINAPI MoveHook(LPCWSTR source, LPCWSTR destination, DWORD flags) {
    const auto error = GetLastError();
    try {
        const auto from = Redirect(source), to = Redirect(destination);
        if (from.empty() != to.empty()) { SetLastError(ERROR_ACCESS_DENIED); return FALSE; }
        SetLastError(error);
        return original_move(from.empty() ? source : from.c_str(), to.empty() ? destination : to.c_str(), flags);
    } catch (...) { SetLastError(ERROR_NOT_ENOUGH_MEMORY); return FALSE; }
}
void WINAPI ExitHook(UINT code) {
    try { Log("BOOTSTRAP_EXIT_PROCESS", "code=" + std::to_string(code) + Stack()); } catch (...) { }
    original_exit(code);
}
LONG NTAPI TerminateHook(HANDLE process, LONG status) {
    const auto error = GetLastError();
    if (!process || process == GetCurrentProcess() || GetProcessId(process) == GetCurrentProcessId()) {
        LogExceptions();
        try { Log("BOOTSTRAP_TERMINATE_PROCESS", "status=" + std::to_string(status) + Stack()); } catch (...) { }
    }
    SetLastError(error);
    return original_terminate(process, status);
}
HANDLE WINAPI ThreadHook(LPSECURITY_ATTRIBUTES attributes, SIZE_T stack_size, LPTHREAD_START_ROUTINE start, LPVOID parameter, DWORD flags, LPDWORD id) {
    const auto error = GetLastError();
    if (start && !tracing) {
        tracing = true;
        try {
            const auto main = reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
            const auto address = reinterpret_cast<std::uintptr_t>(start);
            if (address >= main && address - main < profile::image_size && image_threads.fetch_add(1, std::memory_order_relaxed) < 128) {
                std::ostringstream detail; detail << "start_rva=0x" << std::hex << address - main << Stack();
                Log("BOOTSTRAP_IMAGE_THREAD", detail.str());
                LogExceptions();
            }
        } catch (...) { }
        tracing = false;
    }
    SetLastError(error);
    return original_thread(attributes, stack_size, start, parameter, flags, id);
}
template<class Function>
void* PrepareHook(HMODULE module, const char* name, void* replacement, Function& original) {
    const auto target = reinterpret_cast<void*>(GetProcAddress(module, name));
    void* trampoline = nullptr;
    if (!target) throw std::runtime_error(std::string("Bootstrap trace export missing: ") + name);
    const auto created = MH_CreateHook(target, replacement, &trampoline);
    if (created != MH_OK) throw std::runtime_error(std::string("Bootstrap trace creation failed: ") + name + ",status=" + std::to_string(created));
    original = reinterpret_cast<Function>(trampoline);
    return target;
}
}
void PollBootstrapTrace() noexcept { LogExceptions(); }
void InstallBootstrapTrace() {
    wchar_t requested[8]{};
    if (GetEnvironmentVariableW(L"QYOKALA_BOOTSTRAP_TRACE", requested, 8) != 1 || requested[0] != L'1') return;
    HMODULE pinned = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_PIN | GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCWSTR>(&InstallBootstrapTrace), &pinned))
        throw std::runtime_error("Cannot retain bootstrap diagnostic module");
    const auto initialized = MH_Initialize();
    if (initialized != MH_OK && initialized != MH_ERROR_ALREADY_INITIALIZED) throw std::runtime_error("Cannot initialize bootstrap diagnostics");
    if (!AddVectoredExceptionHandler(0, &ObserveException)) throw std::runtime_error("Cannot observe bootstrap exceptions");
    std::array<void*, 9> targets{};
    unsigned count = 0;
    try {
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "CreateFileW", reinterpret_cast<void*>(&FileHook), original_file);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernel32.dll"), "ExitProcess", reinterpret_cast<void*>(&ExitHook), original_exit);
        targets[count++] = PrepareHook(GetModuleHandleW(L"ntdll.dll"), "NtTerminateProcess", reinterpret_cast<void*>(&TerminateHook), original_terminate);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "GetFileAttributesW", reinterpret_cast<void*>(&AttributesHook), original_attributes);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "GetFileAttributesExW", reinterpret_cast<void*>(&AttributesExHook), original_attributes_ex);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "CreateDirectoryW", reinterpret_cast<void*>(&DirectoryHook), original_directory);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "DeleteFileW", reinterpret_cast<void*>(&DeleteHook), original_delete);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "MoveFileExW", reinterpret_cast<void*>(&MoveHook), original_move);
        targets[count++] = PrepareHook(GetModuleHandleW(L"kernelbase.dll"), "CreateThread", reinterpret_cast<void*>(&ThreadHook), original_thread);
        for (const auto target : targets) if (MH_QueueEnableHook(target) != MH_OK) throw std::runtime_error("Cannot queue bootstrap diagnostics");
    } catch (...) {
        for (unsigned index = 0; index < count; ++index) if (targets[index]) MH_RemoveHook(targets[index]);
        throw;
    }
    if (MH_ApplyQueued() != MH_OK) {
        for (const auto target : targets) Log("BOOTSTRAP_TRACE_ROLLBACK", "disable_status=" + std::to_string(MH_DisableHook(target)));
        throw std::runtime_error("Bootstrap diagnostic transaction failed; trampolines retained until process exit");
    }
    Log("BOOTSTRAP_TRACE_READY", "bounded file failures and exit stacks; SDK Data paths route only when private user data is configured; module retained until process exit");
}
}
