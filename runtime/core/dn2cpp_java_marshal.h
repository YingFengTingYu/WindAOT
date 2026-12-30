#pragma once

#include "dn2cpp_core.h"

// CoreCLR QCalls and the corresponding NativeAOT JavaMarshal imports. The
// GCHandle remains an ordinary WindAOT handle token, including on 32-bit.
int32_t dn2cpp_java_initialize(intptr_t callback);
intptr_t dn2cpp_java_alloc_cross_reference(Dn2CppObject* target, intptr_t context);
int32_t dn2cpp_java_try_get_context(intptr_t handle, intptr_t* context);
void dn2cpp_java_finish(void* args, uintptr_t count, const Dn2CppGCHandle* handles);

// Private adapter between the Java bridge and the runtime handle pool.
Dn2CppGCHandle dn2cpp_java_take_cell();
Dn2CppObject* dn2cpp_java_target(intptr_t handle);
Dn2CppObject* dn2cpp_java_set_target(intptr_t handle, Dn2CppObject* target, Dn2CppObject** expected = nullptr);
void dn2cpp_java_release(intptr_t handle);
void dn2cpp_java_mark_end_locked();
uint64_t dn2cpp_java_weak_generation_locked();
bool dn2cpp_java_weak_cleared_locked(const void* target, uint64_t generation);
void* dn2cpp_java_read_after_bridge(void* (*readLocked)(void*), void* slot);
