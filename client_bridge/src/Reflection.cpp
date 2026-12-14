#include "bridge/Reflection.h"
#include "bridge/BuildProfile.h"
#include <algorithm>
#include <cwchar>
#include <sstream>
#include <stdexcept>
#include <utility>

namespace bridge {
namespace {
ReflectionBindings functions{};
Config config;
Counters statistics;
std::atomic<bool> active{false};

bool Writable(const void* address, std::size_t bytes) {
    MEMORY_BASIC_INFORMATION region{};
    if (!address || !bytes || !VirtualQuery(address, &region, sizeof(region)) || region.State != MEM_COMMIT || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) || !(region.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) return false;
    const auto start = reinterpret_cast<std::uintptr_t>(address);
    const auto end = reinterpret_cast<std::uintptr_t>(region.BaseAddress) + region.RegionSize;
    return start < end && bytes <= end - start;
}
bool ReplaceString(FString* output, const wchar_t* replacement) {
    FString before{};
    std::array<wchar_t, 256> backup{};
    if (!ReadMemory(output, &before, sizeof(before)) || !ReadString(output, backup)) return false;
    const auto count = std::wcslen(replacement) + 1;
    if (count > static_cast<std::size_t>(before.capacity) || !Writable(before.data, count * sizeof(wchar_t)) || !Writable(&output->count, sizeof(output->count))) return false;
    const auto bytes = count * sizeof(wchar_t);
    SIZE_T written = 0;
    const auto new_count = static_cast<std::int32_t>(count);
    const auto data_ok = WriteProcessMemory(GetCurrentProcess(), before.data, replacement, bytes, &written) && written == bytes;
    const auto count_ok = data_ok && WriteProcessMemory(GetCurrentProcess(), &output->count, &new_count, sizeof(new_count), &written) && written == sizeof(new_count);
    if (!count_ok) {
        SIZE_T restored = 0;
        WriteProcessMemory(GetCurrentProcess(), before.data, backup.data(), static_cast<SIZE_T>(before.count) * sizeof(wchar_t), &restored);
        WriteProcessMemory(GetCurrentProcess(), &output->count, &before.count, sizeof(before.count), &restored);
        return false;
    }
    return true;
}
void* Locals(void* frame) {
    void* parameters = nullptr;
    if (!ReadMemory(static_cast<std::byte*>(frame) + profile::frame_locals, &parameters, sizeof(parameters))) return nullptr;
    return parameters;
}
void Ini(void* object, void* frame, void* result) {
    statistics.ini_calls.fetch_add(1, std::memory_order_relaxed);
    auto locals = static_cast<std::byte*>(Locals(frame));
    std::array<wchar_t, 256> file{}, section{}, key{};
    std::int32_t directory = -1;
    const auto valid = locals && ReadString(reinterpret_cast<FString*>(locals), file) && ReadString(reinterpret_cast<FString*>(locals + 0x10), section) && ReadString(reinterpret_cast<FString*>(locals + 0x20), key) && ReadMemory(locals + profile::ini_directory_parameter, &directory, sizeof(directory));
    const auto replacement = valid && active.load(std::memory_order_acquire) ? IniOverride(file.data(), section.data(), key.data(), directory) : nullptr;
    functions.ini.original(object, frame, result);
    if (replacement) {
        // CPPUtil treats an empty value as false for all three selected switches.
        // Reuse the engine-owned buffer, preserving allocator ownership and capacity.
        if (ReplaceString(static_cast<FString*>(result), L"")) {
            statistics.ini_overrides.fetch_add(1, std::memory_order_relaxed);
            try { Log("REFLECTION_INI_OVERRIDE", Utf8(file.data()) + "/" + Utf8(section.data()) + "/" + Utf8(key.data())); } catch (...) { }
        } else { statistics.rejected_reads.fetch_add(1, std::memory_order_relaxed); Log("REFLECTION_OVERRIDE_REJECTED", "INI result buffer"); }
    } else if (!valid) statistics.rejected_reads.fetch_add(1, std::memory_order_relaxed);
}
void Endpoint(void* object, void* frame, void* result) {
    statistics.endpoint_calls.fetch_add(1, std::memory_order_relaxed);
    auto locals = static_cast<std::byte*>(Locals(frame));
    std::array<wchar_t, 256> path{};
    const auto valid = locals && ReadString(reinterpret_cast<FString*>(locals + profile::endpoint_path_parameter), path);
    const auto replace = valid && active.load(std::memory_order_acquire) && Equal(path.data(), L"/query_client_url");
    functions.endpoint.original(object, frame, result);
    if (replace) {
        if (ReplaceString(static_cast<FString*>(result), config.endpoint.c_str())) {
            statistics.endpoint_overrides.fetch_add(1, std::memory_order_relaxed);
            Log("REFLECTION_ENDPOINT_OVERRIDE", "query_client_url -> loopback");
        } else { statistics.rejected_reads.fetch_add(1, std::memory_order_relaxed); Log("REFLECTION_OVERRIDE_REJECTED", "endpoint capacity or output shape"); }
    } else if (!valid) statistics.rejected_reads.fetch_add(1, std::memory_order_relaxed);
}
}
Counters& ReflectionStatistics() noexcept { return statistics; }
ReflectionBindings FindReflectionBindings(HMODULE image) {
    const auto base = reinterpret_cast<std::uintptr_t>(image);
    auto find = [&](std::uint32_t cache, std::uint32_t expected_exec) -> NativeSlot {
        if (cache > profile::image_size - sizeof(void*) || expected_exec >= profile::image_size) throw std::runtime_error("Reflection RVA outside image");
        void* function = nullptr;
        if (!ReadMemory(reinterpret_cast<void*>(base + cache), &function, sizeof(function)) || !function) throw std::runtime_error("Reflection function cache is not initialized");
        NativeExec callback = nullptr;
        const auto slot = reinterpret_cast<void**>(static_cast<std::byte*>(function) + profile::native_exec_slot);
        std::uint32_t flags = 0;
        if (!ReadMemory(static_cast<std::byte*>(function) + profile::function_flags, &flags, sizeof(flags)) || !(flags & 0x400) || !ReadMemory(slot, &callback, sizeof(callback)) || reinterpret_cast<std::uintptr_t>(callback) != base + expected_exec || !Writable(slot, sizeof(void*))) {
            std::ostringstream detail;
            detail << "Reflection native function identity mismatch; cache_rva=0x" << std::hex << cache
                << ",function=0x" << reinterpret_cast<std::uintptr_t>(function) << ",flags=0x" << flags
                << ",callback=0x" << reinterpret_cast<std::uintptr_t>(callback) << ",expected=0x" << base + expected_exec;
            MEMORY_BASIC_INFORMATION allocation{};
            if (callback && VirtualQuery(reinterpret_cast<void*>(callback), &allocation, sizeof(allocation))) detail << ",allocation=0x" << reinterpret_cast<std::uintptr_t>(allocation.AllocationBase) << ",protection=0x" << allocation.Protect;
            throw std::runtime_error(detail.str());
        }
        MEMORY_BASIC_INFORMATION region{};
        if (!VirtualQuery(reinterpret_cast<void*>(callback), &region, sizeof(region)) || region.AllocationBase != image || region.State != MEM_COMMIT || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) || !(region.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) throw std::runtime_error("Reflection callback is not executable inside the verified image");
        return {slot, callback};
    };
    return {find(profile::ini_function_cache, profile::ini_exec), find(profile::endpoint_function_cache, profile::endpoint_exec)};
}
void InstallReflection(ReflectionBindings bindings, Config settings) {
    if (active.load() || !bindings.ini.address || !bindings.endpoint.address || !bindings.ini.original || !bindings.endpoint.original || !Writable(bindings.ini.address, sizeof(void*)) || !Writable(bindings.endpoint.address, sizeof(void*))) throw std::runtime_error("Invalid reflection hook bindings");
    if (*bindings.ini.address != reinterpret_cast<void*>(bindings.ini.original) || *bindings.endpoint.address != reinterpret_cast<void*>(bindings.endpoint.original)) throw std::runtime_error("Reflection dispatch changed before publication");
    config = std::move(settings); functions = bindings;
    active.store(true, std::memory_order_release);
    auto first = InterlockedCompareExchangePointer(bindings.ini.address, reinterpret_cast<void*>(&Ini), reinterpret_cast<void*>(bindings.ini.original));
    if (first != reinterpret_cast<void*>(bindings.ini.original)) { active.store(false); throw std::runtime_error("INI dispatch publication conflict"); }
    auto second = InterlockedCompareExchangePointer(bindings.endpoint.address, reinterpret_cast<void*>(&Endpoint), reinterpret_cast<void*>(bindings.endpoint.original));
    if (second != reinterpret_cast<void*>(bindings.endpoint.original)) {
        active.store(false);
        auto rollback = InterlockedCompareExchangePointer(bindings.ini.address, reinterpret_cast<void*>(bindings.ini.original), reinterpret_cast<void*>(&Ini));
        Log("REFLECTION_ROLLBACK", rollback == reinterpret_cast<void*>(&Ini) ? "INI restored" : "INI slot changed concurrently; module retained");
        throw std::runtime_error("Endpoint dispatch publication conflict");
    }
    Log("REFLECTION_HOOKS_INSTALLED", "two native dispatch slots; no instruction bytes modified");
}
}
