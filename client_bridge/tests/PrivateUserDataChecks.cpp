#include "bridge/Bridge.h"
#include "bridge/PrivateUserData.h"
#include <fstream>
#include <iostream>
#include <iterator>
#include <stdexcept>
#include <vector>

namespace {
void Check(bool condition, const char* reason) { if (!condition) throw std::runtime_error(reason); }
std::filesystem::path InstallRoot() {
    return bridge::ModulePath(nullptr).parent_path().parent_path().parent_path().parent_path();
}
std::filesystem::path Source() { return InstallRoot() / L"SilverPalace/Saved/HeSDKGlobal/Data/QyokalaRoutingCheck"; }
std::string Contents(const std::filesystem::path& path) {
    std::ifstream file(path, std::ios::binary);
    return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
}
void Child() {
    bridge::OpenLog(); bridge::ConfigurePrivateUserData(); bridge::InstallBootstrapTrace();
    Check(bridge::UserDataRouting().Enabled(), "Private routing did not initialize");
    const auto source = Source();
    const auto renamed = source.wstring() + L".renamed";
    Check(bridge::UserDataRouting().Resolve(source.wstring() + L"/../../../Other").empty(), "Traversal escaped SDK root boundary");
    Check(bridge::UserDataRouting().Resolve(InstallRoot().wstring() + L"/SilverPalace/Saved/HeSDKGlobalOther/Data/HeSDK").empty(), "Sibling prefix was incorrectly routed");
    Check(bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Content/Paks/example.pak").wstring()).empty(), "Game resource path was incorrectly routed");
    Check(bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Saved/PersistentDownloadDir/Paks/example.pak").wstring()).empty(), "Downloaded resource path was incorrectly routed");
    Check(bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Saved/Paks/example.pak").wstring()).empty(), "Saved resource path was incorrectly routed");
    Check(!bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Saved/webcache_6613_2/lockfile").wstring()).empty(), "Browser cache path was not routed");
    Check(bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Saved/webcache_assets/example.pak").wstring()).empty(), "Non-cache prefix was incorrectly routed");
    Check(!bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Binaries/Win64/debug.log").wstring()).empty(), "CEF debug log was not routed");
    Check(!bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Saved/SilverPalace_PCD3D_SM6.upipelinecache.jnl").wstring()).empty(), "Shader pipeline journal was not routed");
    Check(bridge::UserDataRouting().Resolve((InstallRoot() / L"SilverPalace/Saved/SilverPalace_PCD3D_SM6.upipelinecache.jnl/example.pak").wstring()).empty(), "Shader file name was incorrectly treated as a directory");
    const auto file = CreateFileW(source.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    Check(file != INVALID_HANDLE_VALUE, "Private CreateFileW failed");
    DWORD written = 0;
    Check(WriteFile(file, "private-routing-ok", 18, &written, nullptr) && written == 18, "Private write failed");
    CloseHandle(file);
    WIN32_FILE_ATTRIBUTE_DATA attributes{};
    Check(GetFileAttributesW(source.c_str()) != INVALID_FILE_ATTRIBUTES, "Private attributes failed");
    Check(GetFileAttributesExW(source.c_str(), GetFileExInfoStandard, &attributes) && attributes.nFileSizeLow == 18, "Private extended attributes failed");
    Check(MoveFileExW(source.c_str(), renamed.c_str(), 0) != FALSE, "Private rename failed");
    Check(GetFileAttributesW(source.c_str()) == INVALID_FILE_ATTRIBUTES && GetLastError() == ERROR_FILE_NOT_FOUND, "Private rename retained old file");
    const auto directory = source.wstring() + L".directory";
    Check(CreateDirectoryW(directory.c_str(), nullptr) != FALSE, "Private directory create failed");
    Check(!MoveFileExW(renamed.c_str(), (InstallRoot() / L"UnexpectedRoutingCheck").c_str(), 0) && GetLastError() == ERROR_ACCESS_DENIED, "Cross-boundary move was not rejected");
    const auto temporary = source.wstring() + L".temporary";
    const auto temporary_file = CreateFileW(temporary.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    Check(temporary_file != INVALID_HANDLE_VALUE, "Private temporary file create failed"); CloseHandle(temporary_file);
    Check(DeleteFileW(temporary.c_str()) != FALSE, "Private delete failed");
    const auto root_temporary = InstallRoot() / L"SilverPalace/Saved/HeSDKGlobal/DcData.json.tmp";
    const auto root_final = InstallRoot() / L"SilverPalace/Saved/HeSDKGlobal/DcData.json";
    const auto root_file = CreateFileW(root_temporary.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    Check(root_file != INVALID_HANDLE_VALUE, "SDK root temporary create failed");
    Check(WriteFile(root_file, "private-routing-ok", 18, &written, nullptr) && written == 18, "SDK root temporary write failed"); CloseHandle(root_file);
    Check(MoveFileExW(root_temporary.c_str(), root_final.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != FALSE, "SDK root atomic save failed");
    Check(GetFileAttributesW(root_temporary.c_str()) == INVALID_FILE_ATTRIBUTES && GetFileAttributesW(root_final.c_str()) != INVALID_FILE_ATTRIBUTES, "SDK root atomic save state differs");
    Check(DeleteFileW(root_final.c_str()) != FALSE, "SDK root file delete failed");
    ExitProcess(0);
}
}
int wmain(int argc, wchar_t** argv) {
    try {
        if (argc == 2 && std::wstring_view(argv[1]) == L"--child") { Child(); return 1; }
        const auto source = Source();
        Check(!std::filesystem::exists(source) && !std::filesystem::exists(source.wstring() + L".renamed"), "Routing smoke-test source already exists");
        const auto private_root = std::filesystem::temp_directory_path() / (L"QyokalaPrivateRouting-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64()));
        std::filesystem::create_directory(private_root);
        Check(SetEnvironmentVariableW(L"QYOKALA_USER_DIRECTORY", private_root.c_str()) && SetEnvironmentVariableW(L"QYOKALA_BOOTSTRAP_TRACE", L"1"), "Cannot set child test environment");
        const auto executable = bridge::ModulePath(nullptr);
        const auto command = L"\"" + executable.wstring() + L"\" --child";
        std::vector<wchar_t> arguments(command.begin(), command.end()); arguments.push_back(0);
        STARTUPINFOW startup{}; startup.cb = sizeof(startup); PROCESS_INFORMATION process{};
        Check(CreateProcessW(executable.c_str(), arguments.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &startup, &process) != FALSE, "Cannot start private routing test child");
        bridge::Handle child(process.hProcess), thread(process.hThread);
        const auto completed = WaitForSingleObject(child.get(), 15000);
        if (completed != WAIT_OBJECT_0) { TerminateProcess(child.get(), 1); WaitForSingleObject(child.get(), 5000); throw std::runtime_error("Private routing test child timed out"); }
        DWORD result = 1; Check(GetExitCodeProcess(child.get(), &result) && result == 0, "Private routing test child failed");
        Check(!std::filesystem::exists(source) && !std::filesystem::exists(source.wstring() + L".renamed") && !std::filesystem::exists(source.wstring() + L".directory"), "A redirected operation modified its original location");
        Check(!std::filesystem::exists(InstallRoot() / L"SilverPalace/Saved/HeSDKGlobal/DcData.json") && !std::filesystem::exists(InstallRoot() / L"SilverPalace/Saved/HeSDKGlobal/DcData.json.tmp"), "SDK root save touched the original location");
        const auto destination = private_root / L"Saved/HeSDKGlobal/Data/QyokalaRoutingCheck.renamed";
        Check(Contents(destination) == "private-routing-ok", "Routed file contents differ");
        std::array<wchar_t, 32768> local{};
        Check(GetEnvironmentVariableW(L"LOCALAPPDATA", local.data(), static_cast<DWORD>(local.size())) != 0, "LOCALAPPDATA unavailable");
        const auto log = std::filesystem::path(local.data()) / L"QyokalaPS/ClientBridge/Logs" / (std::to_wstring(process.dwProcessId) + L".jsonl");
        Check(Contents(log).find("BOOTSTRAP_EXIT_PROCESS") != std::string::npos, "Exit trace was not recorded");
        std::cout << "Private SDK path boundaries, Win32 create/write/attributes/rename/delete, unchanged original location, and exit trace passed.\n";
        return 0;
    } catch (const std::exception& error) { std::cerr << error.what() << '\n'; return 1; }
}
