#pragma once

#include "dn2cpp.h"

// Managed entry points emitted alongside the application.
void windaot_activity_start();
void windaot_activity_create(bool restored);
bool windaot_activity_dispatch(Dn2CppObject* peer, int event);

// Restricted SDK bindings supplied by the JNI host.
void windaot_activity_retain(Dn2CppObject* activity);
void windaot_activity_borrow_state(Dn2CppObject* state);
void windaot_bind_activity(Dn2CppObject* activity);
void windaot_activity_base_create(Dn2CppObject* activity, Dn2CppObject* state);
void windaot_activity_base_event(Dn2CppObject* activity, int event, const char* name);
void windaot_activity_set_view(Dn2CppObject* activity, int32_t id);
