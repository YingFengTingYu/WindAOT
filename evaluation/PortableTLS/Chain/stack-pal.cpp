// Experimental exact ownership layer for .NET's Linux X509Stack PAL.
// Evaluation only: no trust-store discovery or chain verification.
// A successful push transfers one existing certificate reference; copying
// stacks retains references. A borrowed element is valid while its stack lives.
#include <cstdint>
#include <limits>
#include <mutex>
#include <new>
#include <vector>

extern "C" void* CryptoNative_X509UpRef(void*);
extern "C" void CryptoNative_X509Destroy(void*);

namespace {
const size_t kMax = static_cast<size_t>(std::numeric_limits<int32_t>::max());
struct CertificateStack {
    std::mutex mutex;
    std::vector<void*> entries;
    ~CertificateStack() {
        for (void* ptr: entries) CryptoNative_X509Destroy(ptr);
    }
    CertificateStack() = default;
    CertificateStack(const CertificateStack&) = delete;
    CertificateStack& operator=(const CertificateStack&) = delete;
};
CertificateStack* as_stack(void* ptr) {
    return static_cast<CertificateStack*>(ptr);
}
// Locks are already held. Reserve atomically before retaining source refs.
// Self-append is permitted and only copies original entries, not new ones.
int32_t append(CertificateStack& dst, const CertificateStack& src) {
    const size_t n = src.entries.size();
    if (n > kMax - dst.entries.size()) return 0;
    try { dst.entries.reserve(dst.entries.size() + n); }
    catch (...) { return 0; }
    for (size_t i=0; i<n; ++i) {
        auto* cert = CryptoNative_X509UpRef(src.entries[i]);
        // A null stack element is impossible through this contract.
        if (!cert) return 0;
        dst.entries.push_back(cert);
    }
    return 1;
}
} // namespace

extern "C" {
void* CryptoNative_NewX509Stack(void) {
    try { return new CertificateStack; }
    catch (...) { return nullptr; }
}
void CryptoNative_RecursiveFreeX509Stack(void* ptr) {
    delete as_stack(ptr);
}
int32_t CryptoNative_PushX509StackField(void* ptr, void* cert) {
    if (!ptr || !cert) return 0;
    auto& stack = *as_stack(ptr);
    std::lock_guard<std::mutex> lock(stack.mutex);
    if (stack.entries.size() >= kMax) return 0;
    try {
        stack.entries.push_back(cert);
        return 1;
    } catch (...) {
        // Caller retains its reference when insertion fails.
        return 0;
    }
}
int32_t CryptoNative_GetX509StackFieldCount(void* ptr) {
    if (!ptr) return -1;
    auto& stack = *as_stack(ptr);
    std::lock_guard<std::mutex> lock(stack.mutex);
    return static_cast<int32_t>(stack.entries.size());
}
void* CryptoNative_GetX509StackField(void* ptr, int32_t index) {
    if (!ptr || index < 0) return nullptr;
    auto& stack = *as_stack(ptr);
    std::lock_guard<std::mutex> lock(stack.mutex);
    if (static_cast<size_t>(index) >= stack.entries.size()) return nullptr;
    return stack.entries[static_cast<size_t>(index)];
}
int32_t CryptoNative_X509StackAddMultiple(void* dst_ptr, void* src_ptr) {
    if (!dst_ptr) return -1;
    if (!src_ptr) return 1;
    auto& dst = *as_stack(dst_ptr);
    auto& src = *as_stack(src_ptr);
    if (&dst == &src) {
        std::lock_guard<std::mutex> lock(dst.mutex);
        return append(dst, src);
    }
    std::unique_lock<std::mutex> dl(dst.mutex, std::defer_lock);
    std::unique_lock<std::mutex> sl(src.mutex, std::defer_lock);
    std::lock(dl, sl);
    return append(dst, src);
}
} // extern C
