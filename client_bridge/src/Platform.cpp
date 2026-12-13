#include "bridge/Bridge.h"
#include "bridge/BuildProfile.h"
#include <bcrypt.h>
#include <algorithm>
#include <cstring>
#include <fstream>
#include <limits>
#include <stdexcept>
#include <vector>

namespace bridge {
std::filesystem::path ModulePath(HMODULE module) {
    std::array<wchar_t, 32768> value{};
    const auto size = GetModuleFileNameW(module, value.data(), static_cast<DWORD>(value.size()));
    if (!size || size >= value.size()) throw std::runtime_error("Cannot resolve module path");
    return std::filesystem::path(std::wstring(value.data(), size));
}
std::string Utf8(std::wstring_view value) {
    if (value.empty()) return {};
    if (value.size() > static_cast<std::size_t>(std::numeric_limits<int>::max())) throw std::runtime_error("String too large");
    const auto size = static_cast<int>(value.size());
    const auto needed = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.data(), size, nullptr, 0, nullptr, nullptr);
    if (!needed) throw std::runtime_error("UTF-8 conversion failed");
    std::string result(static_cast<std::size_t>(needed), '\0');
    if (WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value.data(), size, result.data(), needed, nullptr, nullptr) != needed) throw std::runtime_error("UTF-8 conversion failed");
    return result;
}
std::string HashFile(const std::filesystem::path& path) {
    std::ifstream input(path, std::ios::binary);
    if (!input) throw std::runtime_error("Cannot read payload for SHA-256");
    BCRYPT_ALG_HANDLE algorithm = nullptr; BCRYPT_HASH_HANDLE hash = nullptr;
    auto cleanup = [&] { if (hash) BCryptDestroyHash(hash); if (algorithm) BCryptCloseAlgorithmProvider(algorithm, 0); };
    try {
        if (BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0) < 0) throw std::runtime_error("SHA-256 provider failed");
        if (BCryptCreateHash(algorithm, &hash, nullptr, 0, nullptr, 0, 0) < 0) throw std::runtime_error("SHA-256 init failed");
        std::array<char, 65536> buffer{};
        while (input) {
            input.read(buffer.data(), static_cast<std::streamsize>(buffer.size()));
            const auto count = input.gcount();
            if (count && BCryptHashData(hash, reinterpret_cast<PUCHAR>(buffer.data()), static_cast<ULONG>(count), 0) < 0) throw std::runtime_error("SHA-256 update failed");
        }
        if (!input.eof()) throw std::runtime_error("Partial payload read");
        std::array<std::uint8_t, 32> digest{};
        if (BCryptFinishHash(hash, digest.data(), static_cast<ULONG>(digest.size()), 0) < 0) throw std::runtime_error("SHA-256 finish failed");
        constexpr char hex[] = "0123456789abcdef";
        std::string result; result.reserve(64);
        for (const auto b : digest) { result += hex[b >> 4]; result += hex[b & 15]; }
        cleanup(); return result;
    } catch (...) { cleanup(); throw; }
}
bool ReadMemory(const void* source, void* destination, std::size_t bytes) noexcept {
    SIZE_T read = 0;
    return source && destination && bytes && ReadProcessMemory(GetCurrentProcess(), source, destination, bytes, &read) && read == bytes;
}
bool ReadString(const FString* source, std::array<wchar_t, 256>& output) noexcept {
    output.fill(0);
    FString string{};
    if (!ReadMemory(source, &string, sizeof(string)) || string.count < 0 || string.capacity < string.count || string.capacity > 65536 || string.count > static_cast<std::int32_t>(output.size())) return false;
    if (!string.count) return true;
    const auto bytes = static_cast<std::size_t>(string.count) * sizeof(wchar_t);
    if (!ReadMemory(string.data, output.data(), bytes) || output[static_cast<std::size_t>(string.count - 1)] != 0) return false;
    return std::find(output.begin(), output.begin() + string.count - 1, L'\0') == output.begin() + string.count - 1;
}
void VerifyClient(const std::filesystem::path& executable) {
    if (executable.filename() != profile::executable || HashFile(executable) != profile::executable_sha256) throw std::runtime_error("Unsupported executable build");
    if (HashFile(executable.parent_path() / profile::base_library) != profile::base_library_sha256) throw std::runtime_error("Unsupported ShippingBase library build");
}
Bindings Resolve(HMODULE module) {
    const auto base = reinterpret_cast<std::uintptr_t>(module);
    IMAGE_DOS_HEADER dos{};
    if (!ReadMemory(module, &dos, sizeof(dos)) || dos.e_magic != IMAGE_DOS_SIGNATURE || dos.e_lfanew < 0 || dos.e_lfanew > 4096) throw std::runtime_error("Invalid target DOS header");
    IMAGE_NT_HEADERS64 pe{};
    if (!ReadMemory(reinterpret_cast<void*>(base + static_cast<std::uint32_t>(dos.e_lfanew)), &pe, sizeof(pe)) || pe.Signature != IMAGE_NT_SIGNATURE || pe.FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 || pe.OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC || pe.OptionalHeader.SizeOfImage != profile::image_size) throw std::runtime_error("Target PE identity mismatch");
    auto address = [&](const profile::Function& function) -> std::uintptr_t {
        if (function.rva > profile::image_size || function.prefix.size() > profile::image_size - function.rva) throw std::runtime_error("RVA outside image");
        const auto value = base + function.rva;
        MEMORY_BASIC_INFORMATION region{};
        if (!VirtualQuery(reinterpret_cast<void*>(value), &region, sizeof(region)) || region.State != MEM_COMMIT || region.AllocationBase != module || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) || !(region.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) throw std::runtime_error("Native function is not executable inside target image");
        std::array<std::uint8_t, 24> bytes{};
        if (!ReadMemory(reinterpret_cast<void*>(value), bytes.data(), bytes.size()) || bytes != function.prefix) throw std::runtime_error("Native function prefix mismatch; bootstrap not installed");
        return value;
    };
    return {reinterpret_cast<GetIni>(address(profile::get_ini)), reinterpret_cast<GetEndpoint>(address(profile::get_endpoint)), reinterpret_cast<AssignWide>(address(profile::assign_wide))};
}
}
