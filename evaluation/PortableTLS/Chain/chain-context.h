// Evaluation contract, deliberately NOT the OpenSSL/.NET X509Chain PAL ABI.
#ifndef WINDAOT_EVAL_CHAIN_CONTEXT_H
#define WINDAOT_EVAL_CHAIN_CONTEXT_H
#include <cstdint>

namespace chain_eval {
enum class TrustMode { ExplicitRoots, SystemOrUser };
enum class TimeMode { HostCurrentTime, ExplicitInstant };
enum class RevocationMode { NoCheck, Required };
enum class DownloadMode { Disabled, Allowed };
enum class PolicyMode { NoExplicitPurposeOrCertificatePolicy, Required };
enum class FlagsMode { Strict, IgnoreErrors };
struct Policy {
    TrustMode trust;
    TimeMode time;
    RevocationMode revocation;
    DownloadMode downloads;
    PolicyMode policy;
    FlagsMode flags;
};
enum class Result { Accepted, Rejected, Unsupported, Error };
struct Store;
struct Context;

// Own independent references, never modify the caller's stack. Null/empty
// roots are not accepted; the caller must name at least one explicit anchor.
Store* create_store(void* explicit_roots);
void destroy_store(Store*);
Context* create_context(const Store*, void* leaf, void* extra, Policy);
void destroy_context(Context*);

Result verify(Context*);
uint32_t verification_flags(const Context*);
int32_t element_count(const Context*);
// An independently retained certificate; caller releases X509Destroy.
void* retain_element(const Context*, int32_t index);
uint32_t element_flags(const Context*, int32_t index);
}
#endif
