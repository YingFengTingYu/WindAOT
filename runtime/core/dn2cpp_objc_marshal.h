#pragma once

#include "dn2cpp_core.h"
#include "platform/apple/dn2cpp_apple_os_version.h"

// ObjectiveCMarshal calls and the Objective-C dispatch path share the target's
// exact function-pointer type, including the stret/fpret distinctions on Intel.
int32_t dn2cpp_objc_initialize(intptr_t beginEnd, intptr_t referenced, intptr_t finalizing);
intptr_t* dn2cpp_objc_tracking_memory(Dn2CppObject* target);
intptr_t dn2cpp_objc_tracking_handle(Dn2CppObject* target);
int32_t dn2cpp_objc_set_message_send(int32_t kind, intptr_t function);
intptr_t dn2cpp_objc_get_message_send(int32_t kind);
void dn2cpp_objc_set_pending_exception(Dn2CppObject* exception);
void dn2cpp_objc_throw_pending();

template<class Send> inline Send dn2cpp_objc_message_send(int32_t kind, Send fallback)
{
    const intptr_t callback = dn2cpp_objc_get_message_send(kind);
    return callback ? reinterpret_cast<Send>(callback) : fallback;
}
