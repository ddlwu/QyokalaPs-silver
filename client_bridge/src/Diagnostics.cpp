#include "bridge/Bridge.h"
#include <fstream>
#include <cstdio>
#include <mutex>
#include <stdexcept>

namespace bridge {
namespace {
std::mutex log_mutex;
std::ofstream log_file;
std::filesystem::path log_directory;
std::string Escape(std::string_view value) {
    std::string result;
    for (const auto c : value) {
        if (c == '"' || c == '\\') { result += '\\'; result += c; }
        else if (c == '\n') result += "\\n";
        else if (c == '\r') result += "\\r";
        else if (static_cast<unsigned char>(c) < 32) result += '?';
        else result += c;
    }
    return result;
}
}
void OpenLog() {
    std::array<wchar_t, 32768> directory{};
    const auto length = GetEnvironmentVariableW(L"LOCALAPPDATA", directory.data(), static_cast<DWORD>(directory.size()));
    if (!length || length >= directory.size()) throw std::runtime_error("LOCALAPPDATA is unavailable");
    log_directory = std::filesystem::path(directory.data()) / L"QyokalaPS" / L"ClientBridge" / L"Logs";
    std::filesystem::create_directories(log_directory);
    log_file.open(log_directory / (std::to_wstring(GetCurrentProcessId()) + L".jsonl"), std::ios::app);
    if (!log_file) throw std::runtime_error("Cannot open bridge diagnostics");
}
std::filesystem::path LogDirectory() { return log_directory; }
void Log(std::string_view event, std::string_view detail) noexcept {
    try {
        std::lock_guard lock(log_mutex);
        if (!log_file) return;
        SYSTEMTIME time{}; GetSystemTime(&time);
        char utc[64]{};
        sprintf_s(utc, "%04u-%02u-%02uT%02u:%02u:%02u.%03uZ", time.wYear, time.wMonth, time.wDay, time.wHour, time.wMinute, time.wSecond, time.wMilliseconds);
        log_file << "{\"utc\":\"" << utc << "\",\"pid\":" << GetCurrentProcessId() << ",\"event\":\"" << Escape(event) << "\",\"detail\":\"" << Escape(detail) << "\"}\n";
        log_file.flush();
    } catch (...) { }
}
}
