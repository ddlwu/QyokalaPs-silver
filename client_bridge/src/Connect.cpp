#include "bridge/Bridge.h"
#include "bridge/BuildProfile.h"
#include "bridge/LocalLauncherHandoff.h"
#include <psapi.h>
#include <shellapi.h>
#include <tlhelp32.h>
#include <winhttp.h>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
class Internet {
    HINTERNET value_;
public:
    explicit Internet(HINTERNET value) : value_(value) { if (!value_) throw std::runtime_error("Local backend HTTP operation failed"); }
    ~Internet() { WinHttpCloseHandle(value_); }
    Internet(const Internet&) = delete;
    Internet& operator=(const Internet&) = delete;
    HINTERNET get() const { return value_; }
};
void CheckBackend(std::uint16_t port) {
    Internet session(WinHttpOpen(L"QyokalaConnect/0.1", WINHTTP_ACCESS_TYPE_NO_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0));
    if (!WinHttpSetTimeouts(session.get(), 3000, 3000, 3000, 3000)) throw std::runtime_error("Cannot configure local HTTP timeout");
    Internet connection(WinHttpConnect(session.get(), L"127.0.0.1", port, 0));
    Internet request(WinHttpOpenRequest(connection.get(), L"GET", L"/query_client_url", nullptr, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0));
    if (!WinHttpSendRequest(request.get(), WINHTTP_NO_ADDITIONAL_HEADERS, 0, WINHTTP_NO_REQUEST_DATA, 0, 0, 0) || !WinHttpReceiveResponse(request.get(), nullptr)) throw std::runtime_error("Start the Rust backend before launching the client");
    DWORD status = 0, size = sizeof(status);
    if (!WinHttpQueryHeaders(request.get(), WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &size, WINHTTP_NO_HEADER_INDEX) || status != 200) throw std::runtime_error("Backend bootstrap did not return HTTP 200");
    std::string body;
    std::array<char, 4096> buffer{};
    for (;;) {
        DWORD count = 0;
        if (!WinHttpReadData(request.get(), buffer.data(), static_cast<DWORD>(buffer.size()), &count)) throw std::runtime_error("Partial backend response");
        if (!count) break;
        if (body.size() + count > 65536) throw std::runtime_error("Backend response exceeds bound");
        body.append(buffer.data(), count);
    }
    if (body.find("\"ReqResult\":\"OK\"") == std::string::npos) throw std::runtime_error("Unexpected local bootstrap contract");
}
bool IsElevated() {
    HANDLE raw = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw)) throw std::runtime_error("Cannot inspect launcher elevation");
    bridge::Handle token(raw);
    TOKEN_ELEVATION elevation{};
    DWORD returned = 0;
    if (!GetTokenInformation(token.get(), TokenElevation, &elevation, sizeof(elevation), &returned) || returned != sizeof(elevation)) throw std::runtime_error("Cannot read launcher elevation");
    return elevation.TokenIsElevated != 0;
}
bool SavedDataNeedsElevation(const std::filesystem::path& executable) {
    const auto install = executable.parent_path().parent_path().parent_path();
    const auto data = install / L"Saved" / L"HeSDKGlobal" / L"Data" / L"HeSDK";
    if (!std::filesystem::exists(data)) return false;
    bridge::Handle file(CreateFileW(data.c_str(), GENERIC_READ | GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr));
    if (file) return false;
    const auto error = GetLastError();
    if (error != ERROR_ACCESS_DENIED) throw std::runtime_error("Cannot inspect game Saved data access: " + std::to_string(error));
    return true;
}
DWORD RunElevated(const std::filesystem::path& executable, std::wstring_view mode) {
    if (IsElevated()) throw std::runtime_error("Game Saved data is inaccessible even with an elevated launcher");
    const auto launcher = bridge::ModulePath(nullptr);
    const auto parameters = std::wstring(mode) + L" \"" + executable.wstring() + L"\"";
    SHELLEXECUTEINFOW operation{};
    operation.cbSize = sizeof(operation);
    operation.fMask = SEE_MASK_NOCLOSEPROCESS;
    operation.lpVerb = L"runas";
    operation.lpFile = launcher.c_str();
    operation.lpParameters = parameters.c_str();
    operation.nShow = SW_SHOWNORMAL;
    bridge::Log("ELEVATION_REQUESTED", "game Saved data requires administrator access; Windows consent is required");
    if (!ShellExecuteExW(&operation)) throw std::runtime_error("Windows elevation was not granted: " + std::to_string(GetLastError()));
    bridge::Handle child(operation.hProcess);
    if (!child || WaitForSingleObject(child.get(), INFINITE) != WAIT_OBJECT_0) throw std::runtime_error("Cannot wait for elevated launcher");
    DWORD code = 0;
    if (!GetExitCodeProcess(child.get(), &code)) throw std::runtime_error("Cannot read elevated launcher result");
    return code;
}
LPTHREAD_START_ROUTINE WaitForSystemLoader(HANDLE process, DWORD pid) {
    const auto local_function = GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "LoadLibraryW");
    if (!local_function) throw std::runtime_error("LoadLibraryW is unavailable");
    HMODULE local_owner = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(local_function), &local_owner)) throw std::runtime_error("Cannot identify system loader module");
    MODULEINFO local_info{};
    if (!GetModuleInformation(GetCurrentProcess(), local_owner, &local_info, sizeof(local_info))) throw std::runtime_error("Cannot inspect system loader module");
    const auto rva = reinterpret_cast<std::uintptr_t>(local_function) - reinterpret_cast<std::uintptr_t>(local_owner);
    if (rva > local_info.SizeOfImage || 24 > local_info.SizeOfImage - rva) throw std::runtime_error("System loader export is outside its module");
    const auto expected_path = bridge::ModulePath(local_owner);
    std::array<std::uint8_t, 24> expected{};
    if (!bridge::ReadMemory(reinterpret_cast<const void*>(local_function), expected.data(), expected.size())) throw std::runtime_error("Cannot inspect system loader export");
    const auto started = GetTickCount64();
    while (GetTickCount64() - started < 5000) {
        if (WaitForSingleObject(process, 0) != WAIT_TIMEOUT) throw std::runtime_error("Client exited before its system loader was ready");
        bridge::Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid));
        if (snapshot) {
            MODULEENTRY32W entry{}; entry.dwSize = sizeof(entry);
            if (Module32FirstW(snapshot.get(), &entry)) do {
                if (!bridge::Equal(entry.szExePath, expected_path.wstring())) continue;
                if (rva > entry.modBaseSize || expected.size() > entry.modBaseSize - rva) throw std::runtime_error("Remote system loader export is outside its module");
                const auto remote = reinterpret_cast<std::uintptr_t>(entry.modBaseAddr) + rva;
                MEMORY_BASIC_INFORMATION region{}; SIZE_T read = 0;
                std::array<std::uint8_t, 24> actual{};
                if (!VirtualQueryEx(process, reinterpret_cast<void*>(remote), &region, sizeof(region)) || region.State != MEM_COMMIT || region.AllocationBase != entry.modBaseAddr || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) || !(region.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE)) || !ReadProcessMemory(process, reinterpret_cast<void*>(remote), actual.data(), actual.size(), &read) || read != actual.size() || actual != expected) throw std::runtime_error("System loader module/export identity mismatch; no remote call made");
                bridge::Log("SYSTEM_LOADER_VERIFIED", "module identity, RVA and live prefix matched");
                return reinterpret_cast<LPTHREAD_START_ROUTINE>(remote);
            } while (Module32NextW(snapshot.get(), &entry));
        }
        Sleep(10);
    }
    throw std::runtime_error("System loader module did not become available within startup deadline");
}
void StartRemoteBridge(HANDLE process, DWORD pid, const std::filesystem::path& dll) {
    HMODULE local = LoadLibraryExW(dll.c_str(), nullptr, DONT_RESOLVE_DLL_REFERENCES);
    if (!local) throw std::runtime_error("Cannot map local bridge export metadata");
    std::uintptr_t rva = 0;
    std::array<std::uint8_t, 24> expected{};
    try {
        const auto start = GetProcAddress(local, "QyokalaBridgeStart");
        MODULEINFO info{};
        if (!start || !GetModuleInformation(GetCurrentProcess(), local, &info, sizeof(info))) throw std::runtime_error("Cannot locate bridge start export");
        rva = reinterpret_cast<std::uintptr_t>(start) - reinterpret_cast<std::uintptr_t>(local);
        if (rva >= info.SizeOfImage || expected.size() > info.SizeOfImage - rva ||
            !bridge::ReadMemory(reinterpret_cast<const void*>(start), expected.data(), expected.size()))
            throw std::runtime_error("Bridge start export lies outside DLL image");
    } catch (...) { FreeLibrary(local); throw; }
    if (!FreeLibrary(local)) throw std::runtime_error("Cannot release local bridge export mapping");
    const auto started = GetTickCount64();
    for (;;) {
        if (WaitForSingleObject(process, 0) != WAIT_TIMEOUT) throw std::runtime_error("Game exited before bridge startup");
        bridge::Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid));
        if (snapshot) {
            MODULEENTRY32W item{}; item.dwSize = sizeof(item);
            if (Module32FirstW(snapshot.get(), &item)) do {
                if (!bridge::Equal(item.szExePath, dll.wstring())) continue;
                if (rva >= item.modBaseSize) throw std::runtime_error("Bridge export RVA outside remote DLL image");
                const auto remote = reinterpret_cast<std::uintptr_t>(item.modBaseAddr) + rva;
                MEMORY_BASIC_INFORMATION region{};
                if (!VirtualQueryEx(process, reinterpret_cast<void*>(remote), &region, sizeof(region)) ||
                    region.AllocationBase != item.modBaseAddr || region.State != MEM_COMMIT ||
                    (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) ||
                    !(region.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)))
                    throw std::runtime_error("Bridge start export is not executable in verified DLL");
                std::array<std::uint8_t, 24> actual{};
                SIZE_T read = 0;
                if (!ReadProcessMemory(process, reinterpret_cast<void*>(remote), actual.data(), actual.size(), &read) ||
                    read != actual.size() || actual != expected)
                    throw std::runtime_error("Bridge export prefix differs from packaged DLL");
                bridge::Handle worker(CreateRemoteThread(process, nullptr, 0, reinterpret_cast<LPTHREAD_START_ROUTINE>(remote), nullptr, 0, nullptr));
                if (!worker) throw std::runtime_error("Cannot start verified bridge worker: " + std::to_string(GetLastError()));
                bridge::Log("BRIDGE_WORKER_STARTED", "pid=" + std::to_string(pid));
                return;
            } while (Module32NextW(snapshot.get(), &item));
        }
        if (GetTickCount64() - started >= 5000) throw std::runtime_error("Loaded bridge DLL was not visible in target module list");
        Sleep(10);
    }
}
std::filesystem::path ProcessImage(HANDLE process) {
    std::array<wchar_t, 32768> path{};
    DWORD length = static_cast<DWORD>(path.size());
    if (!QueryFullProcessImageNameW(process, 0, path.data(), &length) || !length || length >= path.size()) throw std::runtime_error("Cannot identify official process image");
    return std::filesystem::weakly_canonical(std::filesystem::path(std::wstring(path.data(), length)));
}
struct OfficialChild { DWORD pid; bridge::Handle process; };
OfficialChild FindOfficialChild(const std::filesystem::path& executable) {
    bridge::Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0));
    if (!snapshot) throw std::runtime_error("Cannot inspect official process tree");
    std::vector<PROCESSENTRY32W> entries;
    PROCESSENTRY32W entry{}; entry.dwSize = sizeof(entry);
    if (!Process32FirstW(snapshot.get(), &entry)) throw std::runtime_error("Cannot enumerate official processes");
    do { entries.push_back(entry); } while (Process32NextW(snapshot.get(), &entry));
    auto find_parent = [&](DWORD pid) -> const PROCESSENTRY32W* {
        for (const auto& item : entries) if (item.th32ProcessID == pid) return &item;
        return nullptr;
    };
    const auto install = executable.parent_path().parent_path().parent_path().parent_path();
    const auto wrapper_path = std::filesystem::weakly_canonical(install / L"SilverPalaceClient.exe");
    OfficialChild selected{0, bridge::Handle{}};
    for (const auto& item : entries) {
        if (!bridge::Equal(item.szExeFile, bridge::profile::executable)) continue;
        const auto wrapper = find_parent(item.th32ParentProcessID);
        if (!wrapper || !bridge::Equal(wrapper->szExeFile, L"SilverPalaceClient.exe")) continue;
        const auto launcher = find_parent(wrapper->th32ParentProcessID);
        if (!launcher || !bridge::Equal(launcher->szExeFile, L"SilverPalaceLauncherGlobal.exe")) continue;
        bridge::Handle child(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ | SYNCHRONIZE, FALSE, item.th32ProcessID));
        bridge::Handle parent(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, wrapper->th32ProcessID));
        bridge::Handle grandparent(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, launcher->th32ProcessID));
        if (!child || !parent || !grandparent) throw std::runtime_error("Cannot open verified official process tree; run elevated");
        if (!bridge::Equal(ProcessImage(child.get()).wstring(), executable.wstring()) || !bridge::Equal(ProcessImage(parent.get()).wstring(), wrapper_path.wstring())) continue;
        const auto launcher_path = ProcessImage(grandparent.get());
        if (!bridge::Equal(launcher_path.filename().wstring(), L"SilverPalaceLauncherGlobal.exe") ||
            !bridge::Equal(launcher_path.parent_path().parent_path().wstring(), install.parent_path().wstring())) continue;
        if (selected.process) throw std::runtime_error("Multiple verified official games are open; close extra sessions");
        selected.pid = item.th32ProcessID;
        selected.process = std::move(child);
    }
    if (!selected.process) throw std::runtime_error("No official-launcher child game found; press Start Game in the official launcher first");
    return selected;
}
OfficialChild WaitOfficialChild(const std::filesystem::path& executable) {
    const auto start = GetTickCount64();
    while (GetTickCount64() - start < 600000) {
        try { return FindOfficialChild(executable); }
        catch (const std::runtime_error& error) {
            if (std::string_view(error.what()) != "No official-launcher child game found; press Start Game in the official launcher first") throw;
        }
        Sleep(100);
    }
    throw std::runtime_error("Official game did not start within ten minutes");
}
DWORD AttachOfficial(OfficialChild target, const std::filesystem::path& dll) {
    bridge::Log("OFFICIAL_CHILD_VERIFIED", "pid=" + std::to_string(target.pid));
    const auto load_library = WaitForSystemLoader(target.process.get(), target.pid);
    bridge::Handle modules(CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, target.pid));
    if (!modules) throw std::runtime_error("Cannot inspect official game modules");
    MODULEENTRY32W module{}; module.dwSize = sizeof(module);
    if (Module32FirstW(modules.get(), &module)) do {
        if (bridge::Equal(module.szExePath, dll.wstring())) throw std::runtime_error("Bridge DLL is already loaded in this game session");
    } while (Module32NextW(modules.get(), &module));
    const auto prefix = L"Local\\QyokalaBridge-";
    const auto pid = std::to_wstring(target.pid);
    bridge::Handle ready(CreateEventW(nullptr, TRUE, FALSE, (std::wstring(prefix) + L"Ready-" + pid).c_str()));
    bridge::Handle failed(CreateEventW(nullptr, TRUE, FALSE, (std::wstring(prefix) + L"Failed-" + pid).c_str()));
    if (!ready || !failed) throw std::runtime_error("Cannot create bridge readiness events");
    const auto path = dll.wstring();
    const auto bytes = (path.size() + 1) * sizeof(wchar_t);
    void* remote = VirtualAllocEx(target.process.get(), nullptr, bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remote) throw std::runtime_error("Cannot allocate bridge path in official game");
    try {
        SIZE_T written = 0;
        if (!WriteProcessMemory(target.process.get(), remote, path.c_str(), bytes, &written) || written != bytes) throw std::runtime_error("Partial bridge path write");
        bridge::Handle thread(CreateRemoteThread(target.process.get(), nullptr, 0, load_library, remote, 0, nullptr));
        if (!thread || WaitForSingleObject(thread.get(), 15000) != WAIT_OBJECT_0) throw std::runtime_error("Bridge load in official game failed or timed out");
        DWORD loaded = 0;
        if (!GetExitCodeThread(thread.get(), &loaded) || !loaded) throw std::runtime_error("Official game did not load bridge DLL");
        bridge::Log("BRIDGE_DLL_LOADED", "pid=" + std::to_string(target.pid));
    } catch (...) { VirtualFreeEx(target.process.get(), remote, 0, MEM_RELEASE); throw; }
    if (!VirtualFreeEx(target.process.get(), remote, 0, MEM_RELEASE)) throw std::runtime_error("Cannot release temporary bridge path");
    StartRemoteBridge(target.process.get(), target.pid, dll);
    HANDLE events[] = {ready.get(), failed.get(), target.process.get()};
    const auto result = WaitForMultipleObjects(3, events, FALSE, 135000);
    if (result != WAIT_OBJECT_0) {
        bridge::Log("OFFICIAL_BRIDGE_WAIT_FAILED", "wait=" + std::to_string(result));
        throw std::runtime_error("Bridge did not reach verified-ready state in official game; session left open");
    }
    bridge::Log("OFFICIAL_BRIDGE_READY", "pid=" + std::to_string(target.pid));
    std::cout << "Bridge hooks ready in official game PID " << target.pid << ". Verify local login and map entry separately.\n";
    return 0;
}
DWORD WatchOfficial(const std::filesystem::path& executable, const std::filesystem::path& dll) {
    bridge::Log("WAITING_OFFICIAL_CHILD", "press Start Game in official launcher");
    auto target = WaitOfficialChild(executable);
    bridge::Log("OFFICIAL_CHILD_APPEARED", "pid=" + std::to_string(target.pid));
    return AttachOfficial(std::move(target), dll);
}
OfficialChild WaitOwnedGame(HANDLE job, const std::filesystem::path& executable) {
    struct ProcessIds { DWORD assigned; DWORD count; ULONG_PTR ids[64]; };
    static_assert(offsetof(ProcessIds, ids) == 8);
    const auto started = GetTickCount64();
    while (GetTickCount64() - started < 120000) {
        ProcessIds processes{};
        if (!QueryInformationJobObject(job, JobObjectBasicProcessIdList, &processes, sizeof(processes), nullptr)) throw std::runtime_error("Cannot enumerate the new private client job");
        if (processes.count > 64 || processes.assigned > 64) throw std::runtime_error("New private client process count exceeds bound");
        if (!processes.count) throw std::runtime_error("Packaged-game wrapper exited before a game process could be attached");
        OfficialChild selected{0, bridge::Handle{}};
        for (DWORD index = 0; index < processes.count; ++index) {
            const auto pid = static_cast<DWORD>(processes.ids[index]);
            bridge::Handle candidate(OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_CREATE_THREAD | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ | SYNCHRONIZE, FALSE, pid));
            if (!candidate) continue;
            if (!bridge::Equal(ProcessImage(candidate.get()).wstring(), executable.wstring())) continue;
            if (selected.process) throw std::runtime_error("Multiple target games appeared inside the new private client job");
            selected.pid = pid; selected.process = std::move(candidate);
        }
        if (selected.process) return selected;
        Sleep(25);
    }
    throw std::runtime_error("Packaged-game wrapper did not produce the validated game within two minutes");
}
std::filesystem::path PrepareUserDirectory(const std::filesystem::path& requested, const std::filesystem::path& executable) {
    const auto text = requested.wstring();
    if (text.empty() || text.size() > 1024 || text.find_first_of(L"\"\r\n") != std::wstring::npos) throw std::runtime_error("Invalid private user-data directory");
    const auto absolute = std::filesystem::weakly_canonical(std::filesystem::absolute(requested));
    const auto install = std::filesystem::canonical(executable.parent_path().parent_path().parent_path().parent_path());
    for (auto parent = absolute; !parent.empty(); parent = parent.parent_path()) {
        if (bridge::Equal(parent.wstring(), install.wstring())) throw std::runtime_error("Private user data must be outside the official installation");
        if (parent == parent.root_path()) break;
    }
    std::filesystem::create_directories(absolute);
    const auto resolved = std::filesystem::canonical(absolute);
    const auto probe = resolved / (L".qyokala-write-probe-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64()));
    bridge::Handle file(CreateFileW(probe.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE, nullptr));
    if (!file) throw std::runtime_error("Private user-data directory is not writable with the current token");
    bridge::Log("PRIVATE_USER_DIRECTORY_READY", "outside official installation; no elevation requested");
    return resolved;
}
DWORD Launch(const std::filesystem::path& executable, const std::filesystem::path& dll, const std::filesystem::path& user_directory = {}) {
    const auto directory = executable.parent_path().parent_path().parent_path().parent_path();
    auto entry = executable;
    std::unique_ptr<bridge::LocalLauncherHandoff> handoff;
    if (!user_directory.empty()) {
        entry = std::filesystem::canonical(directory / bridge::profile::packaged_wrapper);
        if (bridge::HashFile(entry) != bridge::profile::packaged_wrapper_sha256) throw std::runtime_error("Official packaged-game wrapper identity differs");
        handoff = std::make_unique<bridge::LocalLauncherHandoff>(directory, user_directory);
    }
    bridge::Handle job(CreateJobObjectW(nullptr, nullptr));
    if (!job) throw std::runtime_error("Cannot create client process job");
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    if (!SetInformationJobObject(job.get(), JobObjectExtendedLimitInformation, &limits, sizeof(limits))) throw std::runtime_error("Cannot configure client job");
    auto command = L"\"" + entry.wstring() + L"\" -windowed -ResX=1280 -ResY=720";
    if (!user_directory.empty()) command += L" -SaveToUserDir -UserDir=\"" + user_directory.wstring() + L"\"";
    if (handoff) command += handoff->Arguments();
    std::vector<wchar_t> arguments(command.begin(), command.end()); arguments.push_back(0);
    SECURITY_ATTRIBUTES inherit{}; inherit.nLength = sizeof(inherit); inherit.bInheritHandle = TRUE;
    const auto native_log = bridge::LogDirectory() / (std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64()) + L"-client-native.log");
    bridge::Handle output(CreateFileW(native_log.c_str(), GENERIC_WRITE, FILE_SHARE_READ, &inherit, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr));
    bridge::Handle input(CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, &inherit, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr));
    if (!output || !input) throw std::runtime_error("Cannot open private native client logs");
    SIZE_T attribute_bytes = 0;
    InitializeProcThreadAttributeList(nullptr, 1, 0, &attribute_bytes);
    std::vector<std::uint8_t> attribute_storage(attribute_bytes);
    STARTUPINFOEXW startup{}; startup.StartupInfo.cb = sizeof(startup);
    startup.lpAttributeList = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(attribute_storage.data());
    if (!InitializeProcThreadAttributeList(startup.lpAttributeList, 1, 0, &attribute_bytes)) throw std::runtime_error("Cannot initialize client handle attributes");
    HANDLE inherited[] = {output.get(), input.get()};
    if (!UpdateProcThreadAttribute(startup.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inherited, sizeof(inherited), nullptr, nullptr)) { DeleteProcThreadAttributeList(startup.lpAttributeList); throw std::runtime_error("Cannot restrict inherited client handles"); }
    startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    startup.StartupInfo.hStdInput = input.get(); startup.StartupInfo.hStdOutput = output.get(); startup.StartupInfo.hStdError = output.get();
    PROCESS_INFORMATION process{};
    const auto flags = CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT | (handoff ? CREATE_UNICODE_ENVIRONMENT : 0);
    const auto created = CreateProcessW(entry.c_str(), arguments.data(), nullptr, nullptr, TRUE, flags, handoff ? handoff->Environment() : nullptr, directory.c_str(), &startup.StartupInfo, &process);
    const auto create_error = GetLastError(); DeleteProcThreadAttributeList(startup.lpAttributeList);
    if (!created) throw std::runtime_error("CreateProcess failed: " + std::to_string(create_error));
    bridge::Handle process_handle(process.hProcess), primary_thread(process.hThread);
    try {
        if (!AssignProcessToJobObject(job.get(), process_handle.get())) throw std::runtime_error("Cannot contain the new client process");
        bridge::Log("CLIENT_CREATED", "pid=" + std::to_string(process.dwProcessId));
        if (ResumeThread(primary_thread.get()) == static_cast<DWORD>(-1)) throw std::runtime_error("Cannot start the owned client loader");
        if (!user_directory.empty()) {
            auto child = WaitOwnedGame(job.get(), executable);
            bridge::Log("OWNED_WRAPPER_CHILD_VERIFIED", "wrapper_pid=" + std::to_string(process.dwProcessId) + ",game_pid=" + std::to_string(child.pid));
            process.dwProcessId = child.pid; process_handle = std::move(child.process);
        }
        const auto prefix = L"Local\\QyokalaBridge-";
        const auto pid = std::to_wstring(process.dwProcessId);
        bridge::Handle ready(CreateEventW(nullptr, TRUE, FALSE, (std::wstring(prefix) + L"Ready-" + pid).c_str()));
        bridge::Handle failed(CreateEventW(nullptr, TRUE, FALSE, (std::wstring(prefix) + L"Failed-" + pid).c_str()));
        if (!ready || !failed) throw std::runtime_error("Cannot create bridge readiness events");
        const auto load_library = WaitForSystemLoader(process_handle.get(), process.dwProcessId);
        const auto dll_path = dll.wstring();
        const auto path_bytes = (dll_path.size() + 1) * sizeof(wchar_t);
        void* remote_path = VirtualAllocEx(process_handle.get(), nullptr, path_bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (!remote_path) throw std::runtime_error("Cannot allocate DLL path in owned client");
        SIZE_T written = 0;
        if (!WriteProcessMemory(process_handle.get(), remote_path, dll_path.c_str(), path_bytes, &written) || written != path_bytes) throw std::runtime_error("Partial DLL path write");
        bridge::Handle loader_thread(CreateRemoteThread(process_handle.get(), nullptr, 0, load_library, remote_path, 0, nullptr));
        if (!loader_thread || WaitForSingleObject(loader_thread.get(), 15000) != WAIT_OBJECT_0) throw std::runtime_error("Client bridge load failed or timed out");
        if (!VirtualFreeEx(process_handle.get(), remote_path, 0, MEM_RELEASE)) throw std::runtime_error("Cannot release temporary loader path");
        StartRemoteBridge(process_handle.get(), process.dwProcessId, dll);
        HANDLE events[] = {ready.get(), failed.get(), process_handle.get()};
        const auto result = WaitForMultipleObjects(3, events, FALSE, 135000);
        if (result != WAIT_OBJECT_0) {
            DWORD exit_code = STILL_ACTIVE; GetExitCodeProcess(process_handle.get(), &exit_code);
            bridge::Log("BRIDGE_WAIT_FAILED", "wait=" + std::to_string(result) + ",exit=" + std::to_string(exit_code));
            std::array<std::byte, 4096> processes{};
            if (QueryInformationJobObject(job.get(), JobObjectBasicProcessIdList, processes.data(), static_cast<DWORD>(processes.size()), nullptr)) {
                const auto list = reinterpret_cast<JOBOBJECT_BASIC_PROCESS_ID_LIST*>(processes.data());
                for (DWORD index = 0; index < list->NumberOfProcessIdsInList && index < 64; ++index) bridge::Log("OWNED_JOB_PROCESS", std::to_string(list->ProcessIdList[index]));
            }
            throw std::runtime_error("Bridge did not validate native hooks; wait=" + std::to_string(result) + ", client exit=" + std::to_string(exit_code));
        }
        bridge::Log("CLIENT_BRIDGE_READY", "pid=" + std::to_string(process.dwProcessId));
        std::cout << "Bridge hooks ready in PID " << process.dwProcessId << ". This does not prove game login or map loading.\n";
        if (WaitForSingleObject(process_handle.get(), INFINITE) != WAIT_OBJECT_0) throw std::runtime_error("Cannot wait for client exit");
        DWORD code = 0;
        if (!GetExitCodeProcess(process_handle.get(), &code)) throw std::runtime_error("Cannot read client exit status");
        bridge::Log("CLIENT_EXITED", "pid=" + std::to_string(process.dwProcessId) + ",code=" + std::to_string(code));
        return code;
    } catch (...) {
        if (WaitForSingleObject(process_handle.get(), 0) == WAIT_TIMEOUT) { TerminateProcess(process_handle.get(), 1); WaitForSingleObject(process_handle.get(), 5000); }
        throw;
    }
}
}
int wmain(int argc, wchar_t** argv) {
    try {
        if (argc == 2 && std::wstring_view(argv[1]) == L"--describe") {
            std::cout << "QyokalaClientBridge 0.1\nTarget build: 1.0.1.1, x64\nPrologue login and map entry verified on 2026-12-14; full campaign remains incomplete.\nNo hosts/proxy changes; no on-disk game payload edits.\n"; return 0;
        }
        const auto mode = argc > 1 ? std::wstring_view(argv[1]) : std::wstring_view{};
        const bool private_user_directory = mode == L"--game-userdir";
        const bool no_elevation = private_user_directory || argc == 4 && std::wstring_view(argv[3]) == L"--no-elevation";
        if ((private_user_directory ? argc != 4 : argc != 3 && !no_elevation) ||
            (mode != L"--check" && mode != L"--game" && mode != L"--attach-official" && mode != L"--watch-official" && !private_user_directory)) {
            std::wcerr << L"QyokalaConnect --check <client.exe> [--no-elevation]\nQyokalaConnect --game <client.exe> [--no-elevation]\nQyokalaConnect --game-userdir <client.exe> <private-data-directory>\nQyokalaConnect --attach-official <client.exe> [--no-elevation]\nQyokalaConnect --watch-official <client.exe> [--no-elevation]\n"; return 2;
        }
        bridge::OpenLog();
        const auto executable = std::filesystem::canonical(argv[2]);
        bridge::VerifyClient(executable);
        const auto package = bridge::ModulePath(nullptr).parent_path();
        const auto dll = package / L"QyokalaClientBridge.dll";
        if (!std::filesystem::is_regular_file(dll)) throw std::runtime_error("QyokalaClientBridge.dll is missing beside the launcher");
        const auto config = bridge::ReadConfig(package / L"Qyokala.ClientBridge.ini");
        bridge::Log("CLIENT_FILES_VERIFIED", "dll_sha256=" + bridge::HashFile(dll));
        CheckBackend(config.http_port);
        if (std::wstring_view(argv[1]) == L"--check") { std::cout << "File identity and local HTTP check passed. Game was not launched.\n"; return 0; }
        if (private_user_directory) {
            const auto user_directory = PrepareUserDirectory(argv[3], executable);
            bridge::Log("NO_ELEVATION_LAUNCH", "using the caller token and engine UserDir arguments; no UAC or security setting changes");
            return static_cast<int>(Launch(executable, dll, user_directory));
        }
        if (SavedDataNeedsElevation(executable)) {
            if (no_elevation) throw std::runtime_error("Current token cannot write the installed SDK user data; --no-elevation forbids a UAC request. Use a private user-data directory or an already permitted session.");
            return static_cast<int>(RunElevated(executable, argv[1]));
        }
        if (std::wstring_view(argv[1]) == L"--attach-official") return static_cast<int>(AttachOfficial(FindOfficialChild(executable), dll));
        if (std::wstring_view(argv[1]) == L"--watch-official") return static_cast<int>(WatchOfficial(executable, dll));
        return static_cast<int>(Launch(executable, dll));
    } catch (const std::exception& error) {
        bridge::Log("CONNECT_FAILED", error.what());
        std::cerr << error.what() << '\n'; return 1;
    }
}
