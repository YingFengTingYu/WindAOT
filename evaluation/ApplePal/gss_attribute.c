// Build against either the 11.0.1 NativeAOT archive or a rebuilt Apple PAL.
// This checks an optional attribute query without authenticating a user.
#include <GSS/GSS.h>
#include <stdint.h>
#include <stdio.h>

typedef struct
{
    uint64_t length;
    uint8_t* data;
} Buffer;

extern int32_t NetSecurityNative_IsGetNameAttributeSupported(void);
extern uint32_t NetSecurityNative_GetNameAttribute(uint32_t*, gss_ctx_id_t, const char*, uint32_t,
                                                   int32_t*, int32_t*, Buffer*);
#ifdef CHECK_GSS_RESOLVER
extern const void* SecurityResolveDllImport(const char*);
#endif

int main(void)
{
#ifdef CHECK_GSS_RESOLVER
    if (SecurityResolveDllImport("NetSecurityNative_GetNameAttribute") != (const void*)NetSecurityNative_GetNameAttribute ||
        SecurityResolveDllImport("NetSecurityNative_IsGetNameAttributeSupported") !=
            (const void*)NetSecurityNative_IsGetNameAttributeSupported)
        return 1;
#endif
    if (NetSecurityNative_IsGetNameAttributeSupported() != 0) return 2;

    // The unsupported path must not inspect a context or publish stale data.
    uint32_t minor = UINT32_MAX;
    int32_t available = 1, authenticated = 1;
    uint8_t byte = 42;
    Buffer value = {UINT64_MAX, &byte};
    gss_ctx_id_t context = GSS_C_NO_CONTEXT;
    uint32_t status = NetSecurityNative_GetNameAttribute(&minor, (gss_ctx_id_t)&context, "test", 4,
                                                         &available, &authenticated, &value);
    if (status != GSS_S_COMPLETE || minor != 0 || available != 0 || authenticated != 0 ||
        value.length != 0 || value.data != NULL || byte != 42)
        return 3;
    puts("PASS GSS attribute unavailable and unauthenticated");
    return 0;
}
