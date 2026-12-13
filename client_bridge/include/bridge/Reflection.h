#pragma once
#include "Bridge.h"
namespace bridge {
using NativeExec = void (*)(void*, void*, void*);
struct NativeSlot { void** address; NativeExec original; };
struct ReflectionBindings { NativeSlot ini; NativeSlot endpoint; };
ReflectionBindings FindReflectionBindings(HMODULE image);
void InstallReflection(ReflectionBindings bindings, Config config);
Counters& ReflectionStatistics() noexcept;
}
