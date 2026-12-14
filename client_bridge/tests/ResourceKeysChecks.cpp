#include "bridge/ResourceKeys.h"
#include <iostream>
#include <stdexcept>
#include <string>

namespace {
int checked = 0;
void Check(bool test) { if (!test) throw std::runtime_error("Resource key parser check failed"); ++checked; }
void Reject(const std::string& value) {
    try { (void)bridge::ParseResourceKeys(value); }
    catch (const std::runtime_error&) { ++checked; return; }
    throw std::runtime_error("Malformed resource key manifest accepted");
}
}
int main() {
    try {
        const std::string guid = "0102030405060708090a0b0c0d0e0f10";
        const auto key = std::string(43, 'A') + '='; // Synthetic 32-byte test input.
        const auto row = guid + '\t' + key;
        const auto parsed = bridge::ParseResourceKeys("# Test data only\r\n" + row + "\r\n");
        Check(parsed.size() == 1 && parsed[0].guid == L"0102030405060708090A0B0C0D0E0F10");
        Check(parsed[0].base64 == std::wstring(key.begin(), key.end()));
        Reject(row + '\n' + row);
        Reject(std::string(32, '0') + '\t' + key);
        Reject("invalid\t" + key);
        Reject(guid + '\t' + std::string(44, 'A'));
        Reject(guid + '\t' + std::string(42, 'A') + "B=");
        Reject(guid + '\t' + std::string(42, 'A') + "?=");
        Reject("# No keys\n");
        Reject(std::string(131073, '#'));
        std::cout << checked << " resource key parser checks passed\n";
        return 0;
    } catch (const std::exception& error) { std::cerr << error.what() << '\n'; return 1; }
}
