#include "gss_name_attribute.h"

#if !HAVE_GSSFW_HEADERS
#error This compatibility implementation is only for the Apple GSS framework.
#endif

// Match the no-RFC-6680 branch in the pinned product VMR's pal_gssapi.c.
// COMPLETE describes the query, never authentication or a trusted attribute.
int32_t NetSecurityNative_IsGetNameAttributeSupported(void)
{
    return 0;
}

uint32_t NetSecurityNative_GetNameAttribute(uint32_t* minor, GssCtxId* context,
                                            const char* name, uint32_t length,
                                            int32_t* available, int32_t* authenticated,
                                            PAL_GssBuffer* value)
{
    (void)context;
    (void)name;
    (void)length;
    *available = 0;
    *authenticated = 0;
    *value = (PAL_GssBuffer){0};
    *minor = 0;
    return PAL_GSS_COMPLETE;
}
