#pragma once

#include "pal_types.h"
#include "pal_gssapi.h"

PALEXPORT int32_t NetSecurityNative_IsGetNameAttributeSupported(void);
PALEXPORT uint32_t NetSecurityNative_GetNameAttribute(uint32_t* minor, GssCtxId* context,
                                                      const char* name, uint32_t length,
                                                      int32_t* available, int32_t* authenticated,
                                                      PAL_GssBuffer* value);
