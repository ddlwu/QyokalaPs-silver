#include "bridge/Bridge.h"
#include "bridge/BuildProfile.h"
#include "bridge/ResourceKeys.h"
#include <MinHook.h>
#include <algorithm>
#include <charconv>
#include <fstream>
#include <iomanip>
#include <sstream>
#include <stdexcept>
#include <vector>
#include <cstring>
#include <iterator>
#include <set>

namespace bridge {
namespace {
struct Archive { std::filesystem::path path; std::uint64_t size; std::string hash; };
std::vector<Archive> archives;
std::vector<ResourceKey> resource_keys;
std::atomic<bool> content_prepared{false};
std::atomic<unsigned> content_state{0};
std::atomic<std::uint64_t> next_attempt{0};
std::atomic<std::uint64_t> last_binding_log{0};
std::atomic<DWORD> callback_thread{0};
using ProcessEvent = void(*)(void*, void*, void*);
ProcessEvent original_event = nullptr;
class BindingNotReady final : public std::runtime_error { public: using std::runtime_error::runtime_error; };

bool Inside(const std::filesystem::path& path, const std::filesystem::path& root) {
    const auto relative = path.lexically_relative(root);
    return !relative.empty() && !relative.is_absolute() && *relative.begin() != L"..";
}
bool LiveObject(void* object) {
    const auto array = reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr)) + profile::objects;
    std::int32_t index = -1, count = 0, chunks = 0;
    std::uintptr_t table = 0, chunk = 0;
    void* registered = nullptr;
    return ReadMemory(static_cast<std::byte*>(object) + profile::object_index, &index, sizeof(index)) && index >= 0 &&
        ReadMemory(reinterpret_cast<void*>(array + profile::object_array_count), &count, sizeof(count)) && count <= 2000000 && index < count &&
        ReadMemory(reinterpret_cast<void*>(array + profile::object_array_chunks), &chunks, sizeof(chunks)) && chunks > index / 65536 && chunks <= 64 &&
        ReadMemory(reinterpret_cast<void*>(array), &table, sizeof(table)) &&
        ReadMemory(reinterpret_cast<void*>(table + static_cast<std::uintptr_t>(index / 65536) * sizeof(void*)), &chunk, sizeof(chunk)) &&
        ReadMemory(reinterpret_cast<void*>(chunk + static_cast<std::uintptr_t>(index % 65536) * profile::object_item_size), &registered, sizeof(registered)) && registered == object;
}
void* Native(const profile::Function& function) {
    const auto image = GetModuleHandleW(nullptr);
    const auto address = reinterpret_cast<std::uintptr_t>(image) + function.rva;
    MEMORY_BASIC_INFORMATION region{};
    std::array<std::uint8_t, 24> actual{};
    const auto query = VirtualQuery(reinterpret_cast<void*>(address), &region, sizeof(region));
    const auto readable = ReadMemory(reinterpret_cast<void*>(address), actual.data(), actual.size());
    if (function.rva >= profile::image_size || function.prefix.size() > profile::image_size - function.rva ||
        !query || region.AllocationBase != image ||
        region.State != MEM_COMMIT || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) ||
        !(region.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) ||
        !readable || actual != function.prefix) {
        std::ostringstream reason;
        reason << "rva=0x" << std::hex << function.rva << ",query=" << !!query << ",protection=0x" << region.Protect
            << ",state=0x" << region.State << ",allocation=0x" << reinterpret_cast<std::uintptr_t>(region.AllocationBase)
            << ",read=" << readable << ",prefix_match=" << (actual == function.prefix) << ",actual=";
        for (const auto byte : actual) reason << std::setw(2) << std::setfill('0') << static_cast<unsigned>(byte);
        throw BindingNotReady(reason.str());
    }
    return reinterpret_cast<void*>(address);
}
void ContentEvent(void* object, void* function, void* args) {
    if (content_state.load(std::memory_order_acquire) == 0 && callback_thread.load(std::memory_order_acquire) == GetCurrentThreadId())
        TryMountInstalledContent();
    original_event(object, function, args);
}
bool InvokeMount(void* callback, void* manager, FString* path, bool* result) noexcept {
    __try { *result = reinterpret_cast<bool(*)(void*, const FString*)>(callback)(manager, path); return true; }
    __except(EXCEPTION_EXECUTE_HANDLER) { return false; }
}
bool InvokeRegister(void* callback, void* manager, FString* guid, FString* key, bool* result) noexcept {
    __try { *result = reinterpret_cast<bool(*)(void*, const FString*, const FString*)>(callback)(manager, guid, key); return true; }
    __except(EXCEPTION_EXECUTE_HANDLER) { return false; }
}
void* InvokeManager(void* callback) noexcept {
    __try { return reinterpret_cast<void*(*)()>(callback)(); }
    __except(EXCEPTION_EXECUTE_HANDLER) { return nullptr; }
}
}
void ObserveContentCallbackThread() noexcept {
    DWORD empty = 0;
    callback_thread.compare_exchange_strong(empty, GetCurrentThreadId(), std::memory_order_release);
}
void InstallInstalledContentTick() {
    if (archives.empty()) return;
    try {
        auto target = Native(profile::process_event);
        void* original = nullptr;
        const auto created = MH_CreateHook(target, reinterpret_cast<void*>(&ContentEvent), &original);
        if (created != MH_OK) throw std::runtime_error("Content event hook creation failed: " + std::to_string(created));
        original_event = reinterpret_cast<ProcessEvent>(original);
        const auto enabled = MH_EnableHook(target);
        if (enabled != MH_OK) {
            const auto disabled = MH_DisableHook(target);
            Log("CONTENT_EVENT_ROLLBACK", "disabled=" + std::to_string(disabled) + "; trampoline retained until process exit");
            throw std::runtime_error("Content event hook enable failed: " + std::to_string(enabled));
        }
        Log("CONTENT_EVENT_HOOK_READY", "retries on verified configuration-callback thread; no worker-thread engine calls");
    } catch (const std::exception& error) { Log("CONTENT_EVENT_HOOK_UNAVAILABLE", error.what()); }
}
void ConfigureInstalledContent(const std::filesystem::path& manifest) {
    std::ifstream input(manifest, std::ios::binary);
    if (!input) { Log("CONTENT_DISABLED", "No installed-content manifest beside DLL"); return; }
    if (std::filesystem::file_size(manifest) > 2097152) throw std::runtime_error("Content manifest exceeds size bound");
    const auto executable = ModulePath(nullptr);
    const auto install = std::filesystem::canonical(executable.parent_path().parent_path().parent_path().parent_path());
    const std::array roots{install / L"SilverPalace" / L"Content" / L"Paks",
        install / L"SilverPalace" / L"Saved" / L"PersistentDownloadDir" / L"Paks",
        install / L"SilverPalace" / L"Saved" / L"Paks"};
    std::vector<ResourceKey> prepared_keys;
    const auto key_file = manifest.parent_path() / L"Qyokala.ResourceKeys.tsv";
    if (std::filesystem::exists(key_file)) {
        if (std::filesystem::file_size(key_file) > 131072) throw std::runtime_error("Resource key manifest exceeds bound");
        std::ifstream key_input(key_file, std::ios::binary);
        if (!key_input) throw std::runtime_error("Cannot read local resource key manifest");
        const std::string text{std::istreambuf_iterator<char>(key_input), std::istreambuf_iterator<char>()};
        if (key_input.bad()) throw std::runtime_error("Incomplete resource key manifest read");
        prepared_keys = ParseResourceKeys(text);
    }
    std::set<std::wstring> known_guids;
    for (const auto& key : prepared_keys) known_guids.insert(key.guid);
    std::vector<Archive> validated;
    unsigned hash_checked = 0, metadata_checked = 0;
    Log("CONTENT_VALIDATION_BEGIN", "prepared SHA-256 manifest; timestamp-bound rows reuse the external preparer's full hash check");
    std::string line;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty() || line.front() == '#') continue;
        if (validated.size() >= 2048 || line.size() > 2048) throw std::runtime_error("Content manifest count/line exceeds bound");
        const auto first = line.find('\t'), second = line.find('\t', first == std::string::npos ? first : first + 1);
        if (first == std::string::npos || second == std::string::npos) throw std::runtime_error("Malformed content manifest row");
        const auto relative = std::filesystem::path(line.substr(0, first));
        if (relative.is_absolute() || relative.has_root_name() || relative.extension() != L".pak") throw std::runtime_error("Unexpected content manifest path");
        for (const auto& part : relative) if (part == L"..") throw std::runtime_error("Content manifest path traversal");
        const auto path = std::filesystem::canonical(install / relative);
        if (!std::any_of(roots.begin(), roots.end(), [&](const auto& root) { return Inside(path, root); }))
            throw std::runtime_error("Content path outside installed resource directories");
        std::uint64_t size = 0;
        const auto number = std::string_view(line).substr(first + 1, second - first - 1);
        const auto parsed = std::from_chars(number.data(), number.data() + number.size(), size);
        const auto third = line.find('\t', second + 1);
        const auto hash = line.substr(second + 1, third == std::string::npos ? third : third - second - 1);
        if (parsed.ec != std::errc{} || parsed.ptr != number.data() + number.size() || !size || size > 2147483648ULL ||
            hash.size() != 64 || hash.find_first_not_of("0123456789abcdef") != std::string::npos ||
            !std::filesystem::is_regular_file(path) || std::filesystem::file_size(path) != size)
            throw std::runtime_error("Installed archive differs from prepared manifest");
        if (third != std::string::npos) {
            std::uint64_t expected_time = 0;
            const auto time = std::string_view(line).substr(third + 1);
            const auto parsed_time = std::from_chars(time.data(), time.data() + time.size(), expected_time);
            WIN32_FILE_ATTRIBUTE_DATA attributes{};
            if (parsed_time.ec != std::errc{} || parsed_time.ptr != time.data() + time.size() || !expected_time ||
                !GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &attributes))
                throw std::runtime_error("Prepared archive timestamp is invalid");
            const auto actual_time = (static_cast<std::uint64_t>(attributes.ftLastWriteTime.dwHighDateTime) << 32) | attributes.ftLastWriteTime.dwLowDateTime;
            if (actual_time != expected_time) throw std::runtime_error("Archive changed since the external SHA-256 check; prepare content again");
            ++metadata_checked;
        } else {
            if (HashFile(path) != hash) throw std::runtime_error("Installed archive SHA-256 differs");
            ++hash_checked;
        }
        if (std::any_of(validated.begin(), validated.end(), [&](const Archive& a) { return Equal(a.path.wstring(), path.wstring()); }))
            throw std::runtime_error("Duplicate content archive");
        std::array<std::uint8_t, profile::pak_footer_size> footer{};
        std::ifstream pak(path, std::ios::binary);
        if (size < footer.size() || !pak.seekg(-static_cast<std::streamoff>(footer.size()), std::ios::end) ||
            !pak.read(reinterpret_cast<char*>(footer.data()), static_cast<std::streamsize>(footer.size())))
            throw std::runtime_error("Installed PAK footer unavailable");
        std::uint32_t magic = 0, version = 0;
        std::memcpy(&magic, footer.data() + 17, sizeof(magic));
        std::memcpy(&version, footer.data() + 21, sizeof(version));
        if (magic != profile::pak_magic || version != profile::pak_version) throw std::runtime_error("Unsupported installed PAK layout");
        std::wostringstream digits;
        digits << std::uppercase << std::hex << std::setfill(L'0');
        for (std::size_t i = 0; i < 16; i += 4) {
            std::uint32_t word = 0;
            std::memcpy(&word, footer.data() + i, sizeof(word));
            digits << std::setw(8) << word;
        }
        const auto guid = digits.str();
        if (guid != std::wstring(32, L'0') && !known_guids.contains(guid))
            throw std::runtime_error("Installed resource key is missing for GUID " + Utf8(guid));
        validated.push_back({path, size, hash});
        if (validated.size() % 64 == 0) Log("CONTENT_VALIDATION_PROGRESS", "archives=" + std::to_string(validated.size()));
    }
    if (!input.eof() || validated.empty()) throw std::runtime_error("Incomplete installed-content manifest");
    archives = std::move(validated);
    resource_keys = std::move(prepared_keys);
    content_prepared.store(true, std::memory_order_release);
    Log("CONTENT_MANIFEST_READY", "archives=" + std::to_string(archives.size()) + ",dynamic_keys=" + std::to_string(resource_keys.size()) +
        ",runtime_hash_checks=" + std::to_string(hash_checked) + ",prepared_timestamp_checks=" + std::to_string(metadata_checked) + "; key values omitted from logs");
}
void TryMountInstalledContent() noexcept {
    if (!content_prepared.load(std::memory_order_acquire) || archives.empty() || content_state.load(std::memory_order_acquire) != 0) return;
    const auto now = GetTickCount64();
    auto due = next_attempt.load(std::memory_order_relaxed);
    if (now < due || !next_attempt.compare_exchange_strong(due, now + 250, std::memory_order_relaxed)) return;
    try {
        auto get = Native(profile::pak_manager);
        auto mount = Native(profile::mount_installed_pak);
        auto register_key = resource_keys.empty() ? nullptr : Native(profile::register_pak_key);
        unsigned idle = 0;
        if (!content_state.compare_exchange_strong(idle, 1, std::memory_order_acq_rel)) return;
        auto manager = InvokeManager(get);
        void* vtable = nullptr;
        if (!manager || !LiveObject(manager) || !ReadMemory(manager, &vtable, sizeof(vtable)) ||
            reinterpret_cast<std::uintptr_t>(vtable) < reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr)) ||
            reinterpret_cast<std::uintptr_t>(vtable) >= reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr)) + profile::image_size)
            throw std::runtime_error("Pak manager identity is not plausible");
        unsigned registered = 0;
        for (const auto& key : resource_keys) {
            if (!LiveObject(manager)) throw std::runtime_error("Pak manager was replaced during key registration");
            FString guid{const_cast<wchar_t*>(key.guid.c_str()), static_cast<std::int32_t>(key.guid.size() + 1), static_cast<std::int32_t>(key.guid.size() + 1)};
            FString value{const_cast<wchar_t*>(key.base64.c_str()), static_cast<std::int32_t>(key.base64.size() + 1), static_cast<std::int32_t>(key.base64.size() + 1)};
            bool accepted = false;
            if (!InvokeRegister(register_key, manager, &guid, &value, &accepted) || !accepted)
                throw std::runtime_error("Native resource-key registration rejected GUID " + Utf8(key.guid) + "; restart required; registration has no unregister API");
            ++registered;
            Log("RESOURCE_KEY_REGISTERED", "guid=" + Utf8(key.guid));
        }
        Log("RESOURCE_KEYS_READY", "registered=" + std::to_string(registered) + "; values omitted");
        Log("CONTENT_MOUNT_BEGIN", "archives=" + std::to_string(archives.size()) + ",thread=" + std::to_string(GetCurrentThreadId()) + "; game configuration callback");
        unsigned mounted = 0, failed = 0;
        for (const auto& archive : archives) {
            if (!LiveObject(manager)) throw std::runtime_error("Pak manager was replaced during mounting");
            const auto path = archive.path.wstring();
            FString value{const_cast<wchar_t*>(path.c_str()), static_cast<std::int32_t>(path.size() + 1), static_cast<std::int32_t>(path.size() + 1)};
            bool accepted = false;
            const auto returned = InvokeMount(mount, manager, &value, &accepted);
            if (!returned) throw std::runtime_error("Native archive mount raised an exception; remaining mounts stopped");
            if (accepted) ++mounted; else ++failed;
            Log(accepted ? "CONTENT_MOUNT_ACCEPTED" : "CONTENT_MOUNT_REJECTED", Utf8(archive.path.filename().wstring()));
        }
        Log("CONTENT_MOUNT_FINISHED", "accepted=" + std::to_string(mounted) + ",rejected=" + std::to_string(failed) + "; does not establish map entry");
        content_state.store(2, std::memory_order_release);
    } catch (const BindingNotReady& error) {
        const auto previous = last_binding_log.exchange(now, std::memory_order_relaxed);
        if (!previous || now - previous >= 1000) Log("CONTENT_BINDINGS_WAITING", error.what());
        // No mount call was made. Later game callbacks can safely retry validation.
    } catch (const std::exception& error) {
        Log("CONTENT_MOUNT_UNAVAILABLE", error.what());
        content_state.store(3, std::memory_order_release);
    } catch (...) { Log("CONTENT_MOUNT_UNAVAILABLE", "unknown failure"); content_state.store(3, std::memory_order_release); }
}
}
