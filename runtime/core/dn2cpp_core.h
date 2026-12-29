Warning: truncated output (original token count: 167108)
Total output lines: 11202

//
// dn2cpp minimal runtime — object model and intrinsics for transpiled IL.
//
// Runtime-INTERNAL core header: the whole object model + intrinsic surface,
// without the portable-SIMD vector surface. The vector ops live in
// dn2cpp_vectors.h, which under DN2CPP_USE_HIGHWAY=ON pulls ~100k preprocessed
// lines of hwy/highway.h — kept out of here so no runtime TU pays for it.

#pragma once

#include <cstdint>
#include <cstddef> // offsetof — the decimal layout assertions below
#include <cstdlib>
#include <cstring>
#include <cstdio>
#include <cmath>
#include <atomic> // std::atomic — the static-constructor guard cell (dn2cpp_cctor_run_once)
#include <mutex>  // P/Invoke resolver registry and runtime synchronization
#include <exception>
#include <type_traits>
#include <limits>
#include <string>
#include "dn2cpp_metadata.h"
#include "dn2cpp_process_architecture.h"

template<class T, size_t N>
constexpr size_t dn2cpp_array_count(const T (&)[N]) { return N; }

// For operations where both branches must type-check under C++11.
// Keep discarded statements in the C++17 SIMD templates.
#if __cplusplus >= 201703L || (defined(_MSVC_LANG) && _MSVC_LANG >= 201703L)
#define DN2CPP_IF_CONSTEXPR if constexpr
#define DN2CPP_MAYBE_UNUSED [[maybe_unused]]
#define DN2CPP_FALLTHROUGH [[fallthrough]]
#else
#define DN2CPP_IF_CONSTEXPR if
#if defined(__GNUC__) || defined(__clang__)
#define DN2CPP_MAYBE_UNUSED __attribute__((unused))
#else
#define DN2CPP_MAYBE_UNUSED
#endif
// Clang rejects the standard C++17 attribute under strict C++11.
#if defined(__has_attribute)
#if __has_attribute(fallthrough)
#define DN2CPP_FALLTHROUGH __attribute__((fallthrough))
#endif
#endif
#ifndef DN2CPP_FALLTHROUGH
#define DN2CPP_FALLTHROUGH ((void)0)
#endif
#endif

// Marks a host-facing ABI hook resolved by name from outside the process image
// (dn2cpp_gdext_init as the .gdextension entry symbol; dn2cpp_runtime_quiesce
// and dn2cpp_set_native_callback_gc_registration via dlsym/GetProcAddress).
// The build is -fvisibility=hidden, so only this keeps a symbol in the export
// trie. On Windows the opposite applies: these hooks live in the
// dn2cpp_runtime static library, which WINDOWS_EXPORT_ALL_SYMBOLS on the DLL
// target does not reach, so they must be dllexport.
#if defined(_WIN32) && !defined(__CYGWIN__)
#define DN2CPP_RT_EXPORT __declspec(dllexport)
#else
#define DN2CPP_RT_EXPORT __attribute__((visibility("default")))
#endif

// Placement qualifier for a data-segment global that can hold a live pointer to
// a GC object. On the Emscripten/wasm GC build it corrals the global into the
// `dn2cpp_roots` section, which the runtime registers via GC_add_roots at init:
// bdwgc's EMSCRIPTEN arm reports an EMPTY static-data root range, so data-segment
// globals are otherwise invisible to the collector. Empty everywhere else —
// native Boehm scans the whole data segment — so it must stay behaviour-neutral.
#if defined(__EMSCRIPTEN__) && defined(DN2CPP_USE_BOEHM_GC)
#define DN2CPP_GC_STATIC_ROOT __attribute__((section("dn2cpp_roots")))
#else
#define DN2CPP_GC_STATIC_ROOT
#endif

// No-inline qualifier stamped on a [MethodImpl(MethodImplOptions.NoInlining)]
// method. Not merely a size hint: under the conservative (Boehm) GC a helper
// holding the last live reference to a soon-to-be-finalized object must be a
// real call frame, so that on return the pointer is gone from the caller's
// callee-saved registers instead of pinning the object. cl.exe silently ignores
// [[gnu::noinline]], hence the __declspec spelling (clang-cl defines __clang__
// and takes the attribute arm).
#if defined(_MSC_VER) && !defined(__clang__)
#define DN2CPP_NOINLINE __declspec(noinline)
#else
#define DN2CPP_NOINLINE [[gnu::noinline]]
#endif

// Keeps a call to a rare slow path out of the hot code of its callers.
#if defined(_MSC_VER) && !defined(__clang__)
#define DN2CPP_COLD
#else
#define DN2CPP_COLD [[gnu::cold]]
#endif

// Precedes a thread_local with a constant initializer. Other translation units then
// address the variable directly instead of through a wrapper that asks for a dynamic
// initializer. Older GCC uses the normal C++11 TLS wrapper and its weak
// initializer reference. The variable itself still has hidden visibility.
#if defined(__clang__)
#define DN2CPP_CONSTINIT [[clang::require_constant_initialization]]
#elif defined(__GNUC__) && __GNUC__ >= 10
#define DN2CPP_CONSTINIT __constinit
#else
#define DN2CPP_CONSTINIT
#endif

// On arm64 clang loads List<T>._size and _version together if they share eight bytes, and
// that load waits for the store of _version which every write to the list makes.
#if defined(__aarch64__)
#define DN2CPP_LIST_VERSION_ALIGN alignas(8)
#else
#define DN2CPP_LIST_VERSION_ALIGN
#endif

// Some Linux ILP32 C ABIs (e.g. i386 and SH4) give native wide fields
// four-byte alignment. Managed wide storage in this runtime requires eight.
// Keep this target rule separate from native P/Invoke layouts and avoid
// changing the packing of enclosing explicit-layout arms on MSVC.
#if defined(__linux__) && !defined(__ANDROID__) && UINTPTR_MAX == UINT32_MAX
#define DN2CPP_MANAGED_WIDE_ALIGN alignas(8)
#else
#define DN2CPP_MANAGED_WIDE_ALIGN
#endif

// Statement-only: keep the shared body out of individual forwarders without
// removing it from the inliner's consideration at ordinary call sites.
#if defined(__has_cpp_attribute)
#if defined(__clang__) && __has_cpp_attribute(clang::noinline)
#define DN2CPP_NOINLINE_CALL [[clang::noinline]]
#elif defined(_MSC_VER) && __has_cpp_attribute(msvc::noinline_calls)
#define DN2CPP_NOINLINE_CALL [[msvc::noinline_calls]]
#endif
#endif
#ifndef DN2CPP_NOINLINE_CALL
#define DN2CPP_NOINLINE_CALL
#endif

// The fallback keeps definitions in the generated header valid across translation units.
#if defined(_MSC_VER)
#define DN2CPP_FORCE_INLINE __forceinline
#elif defined(__clang__) || defined(__GNUC__)
#define DN2CPP_FORCE_INLINE inline __attribute__((always_inline))
#else
#define DN2CPP_FORCE_INLINE inline
#endif

// The emitter passes an already evaluated IL stack value, not its source expression.
#if defined(__clang__) || defined(__GNUC__)
#define DN2CPP_IS_KNOWN_CONSTANT(value) __builtin_constant_p(value)
#else
#define DN2CPP_IS_KNOWN_CONSTANT(value) (static_cast<void>(value), false)
#endif

// States what the optimizer cannot derive. The condition must have no side effects.
#if defined(__clang__)
#define DN2CPP_ASSUME(condition) __builtin_assume(condition)
#elif defined(_MSC_VER)
#define DN2CPP_ASSUME(condition) __assume(condition)
#elif defined(__GNUC__)
#define DN2CPP_ASSUME(condition) ((condition) ? static_cast<void>(0) : __builtin_unreachable())
#else
#define DN2CPP_ASSUME(condition) static_cast<void>(0)
#endif

// A use after a potential collection keeps an earlier nested-call operand live
// across that collection. Binaryen's SpillPointers pass can then move the wasm
// operand-stack value into GC-scanned linear memory. Native collectors already
// scan registers and stacks directly, so the marker compiles away there.
#if defined(__EMSCRIPTEN__) && defined(DN2CPP_USE_BOEHM_GC)
#define DN2CPP_WEB_GC_LIVENESS(obj) dn2cpp_keep_alive((const void*)(obj))
#else
#define DN2CPP_WEB_GC_LIVENESS(obj) ((void)0)
#endif

// ---- MSVC-compat overflow-checked arithmetic ----
// The *.ovf lowering emits bare __builtin_{add,sub,mul}_overflow(T, T, T*) into
// generated code. cl.exe has no such builtins, so these same-named,
// same-signature stand-ins let every already-generated call site resolve by
// ordinary overload resolution with no codegen changes.
#if defined(_MSC_VER) && !defined(__clang__)
inline bool __builtin_add_overflow(uint32_t a, uint32_t b, uint32_t* res)
{ *res = a + b; return *res < a; }
inline bool __builtin_add_overflow(uint64_t a, uint64_t b, uint64_t* res)
{ *res = a + b; return *res < a; }
inline bool __builtin_sub_overflow(uint32_t a, uint32_t b, uint32_t* res)
{ *res = a - b; return a < b; }
inline bool __builtin_sub_overflow(uint64_t a, uint64_t b, uint64_t* res)
{ *res = a - b; return a < b; }
inline bool __builtin_mul_overflow(uint32_t a, uint32_t b, uint32_t* res)
{ uint64_t r = (uint64_t)a * (uint64_t)b; *res = (uint32_t)r; return r > 0xFFFFFFFFull; }
inline bool __builtin_mul_overflow(uint64_t a, uint64_t b, uint64_t* res)
{ *res = a * b; return a != 0 && *res / a != b; }

// Signed variants wrap in the unsigned domain and then test sign bits, avoiding
// signed-overflow UB: the sign bits of a, b and the result alone decide whether
// the infinite-precision result was out of range.
inline bool __builtin_add_overflow(int32_t a, int32_t b, int32_t* res)
{
    uint32_t ur = (uint32_t)a + (uint32_t)b;
    *res = (int32_t)ur;
    return ((a ^ (int32_t)ur) & (b ^ (int32_t)ur)) < 0;
}
inline bool __builtin_add_overflow(int64_t a, int64_t b, int64_t* res)
{
    uint64_t ur = (uint64_t)a + (uint64_t)b;
    *res = (int64_t)ur;
    return ((a ^ (int64_t)ur) & (b ^ (int64_t)ur)) < 0;
}
inline bool __builtin_sub_overflow(int32_t a, int32_t b, int32_t* res)
{
    uint32_t ur = (uint32_t)a - (uint32_t)b;
    *res = (int32_t)ur;
    return ((a ^ b) & (a ^ (int32_t)ur)) < 0;
}
inline bool __builtin_sub_overflow(int64_t a, int64_t b, int64_t* res)
{
    uint64_t ur = (uint64_t)a - (uint64_t)b;
    *res = (int64_t)ur;
    return ((a ^ b) & (a ^ (int64_t)ur)) < 0;
}
inline bool __builtin_mul_overflow(int32_t a, int32_t b, int32_t* res)
{
    int64_t r = (int64_t)a * (int64_t)b; // exact: int32 x int32 always fits in int64
    *res = (int32_t)r;
    return r < INT32_MIN || r > INT32_MAX;
}
inline bool __builtin_mul_overflow(int64_t a, int64_t b, int64_t* res)
{
    if (a == 0 || b == 0) { *res = 0; return false; }
    if ((a == -1 && b == INT64_MIN) || (b == -1 && a == INT64_MIN))
        return true; // the one product magnitude that itself overflows int64_t
    int64_t r = (int64_t)((uint64_t)a * (uint64_t)b); // wraps mod 2^64, well-defined
    *res = r;
    return r / a != b; // round-trip check; a==-1 already excluded above (no INT64_MIN/-1 divide)
}
#endif

// ---- MSVC-compat GCC/Clang builtins used directly by generated codegen ----
// Generated code also emits __builtin_alloca (localloc/stackalloc),
// __builtin_{clz,ctz,popcount}[ll] (BitOperations), __builtin_trap (unreachable
// sites) and __atomic_{load_n,store_n,thread_fence} (Volatile.Read/Write).
// cl.exe has none of them; these stand-ins keep every call site resolving
// unchanged, and the whole block compiles out on POSIX so generated source stays
// byte-identical. The *ZeroCount call sites already guard a zero operand.
#if defined(_MSC_VER) && !defined(__clang__)
#include <intrin.h> // _BitScanReverse/_BitScanForward (bsr/bsf, universal on x86-64)
#include <malloc.h> // _alloca

#define __builtin_alloca(n) _alloca(n)

[[noreturn]] inline void __builtin_trap() { std::abort(); }

inline int __builtin_clz(uint32_t x) { unsigned long i; _BitScanReverse(&i, x); return 31 - (int)i; }
inline int __builtin_ctz(uint32_t x) { unsigned long i; _BitScanForward(&i, x); return (int)i; }
#if defined(_M_IX86)
inline int __builtin_clzll(uint64_t x)
{
    uint32_t high = (uint32_t)(x >> 32);
    return high != 0 ? __builtin_clz(high) : 32 + __builtin_clz((uint32_t)x);
}
inline int __builtin_ctzll(uint64_t x)
{
    uint32_t low = (uint32_t)x;
    return low != 0 ? __builtin_ctz(low) : 32 + __builtin_ctz((uint32_t)(x >> 32));
}
#else
inline int __builtin_clzll(uint64_t x) { unsigned long i; _BitScanReverse64(&i, x); return 63 - (int)i; }
inline int __builtin_ctzll(uint64_t x) { unsigned long i; _BitScanForward64(&i, x); return (int)i; }
#endif
// Software popcount (SWAR) — no hardware POPCNT dependency, unlike MSVC's __popcnt.
inline int __builtin_popcount(uint32_t x)
{
    x = x - ((x >> 1) & 0x55555555u);
    x = (x & 0x33333333u) + ((x >> 2) & 0x33333333u);
    x = (x + (x >> 4)) & 0x0F0F0F0Fu;
    return (int)((x * 0x01010101u) >> 24);
}
inline int __builtin_popcountll(uint64_t x)
{
    x = x - ((x >> 1) & 0x5555555555555555ull);
    x = (x & 0x3333333333333333ull) + ((x >> 2) & 0x3333333333333333ull);
    x = (x + (x >> 4)) & 0x0F0F0F0F0F0F0F0Full;
    return (int)((x * 0x0101010101010101ull) >> 56);
}

// An aligned 1/2/4/8-byte scalar or pointer load/store is atomic on x86-64;
// seq_cst ordering comes from full fences around the access. The memorder
// argument (always __ATOMIC_SEQ_CST from codegen) is accepted and ignored.
#ifndef __ATOMIC_SEQ_CST
#define __ATOMIC_SEQ_CST 5
#endif
template <typename T> inline T __atomic_load_n(T* p, int)
{
    std::atomic_thread_fence(std::memory_order_seq_cst);
    T v = *static_cast<volatile T*>(p);
    std::atomic_thread_fence(std::memory_order_seq_cst);
    return v;
}
template <typename T> inline void __atomic_store_n(T* p, T val, int)
{
    std::atomic_thread_fence(std::memory_order_seq_cst);
    *static_cast<volatile T*>(p) = val;
    std::atomic_thread_fence(std::memory_order_seq_cst);
}
inline void __atomic_thread_fence(int) { std::atomic_thread_fence(std::memory_order_seq_cst); }
#endif

// P/Invoke: bind a generated C++-side alias to a native C symbol's assembler
// name. The alias name (dn2cpp_pinvoke_<entry>) differs from the C symbol so the
// extern "C" declaration never collides with a system header's prototype for the
// same entry point. __USER_LABEL_PREFIX__ is `_` on Mach-O and empty on ELF.
// cl.exe has no GNU asm-label extension, so CppEmitter emits a different
// declaration shape there and never invokes this macro; it sits inert.
#define DN2CPP_PINVOKE_STR2(x) #x
#define DN2CPP_PINVOKE_STR(x) DN2CPP_PINVOKE_STR2(x)
#define DN2CPP_PINVOKE_ASM(sym) asm(DN2CPP_PINVOKE_STR(__USER_LABEL_PREFIX__) sym)

struct Dn2CppTypeInfo;

// CLI typed references retain an interior managed address and its exact type handle.
struct Dn2CppTypedReference
{
    uint8_t* f__value;
    intptr_t f__type;
};
struct Dn2CppObject;
struct Dn2CppType;
struct Dn2CppString;
struct Dn2CppNumberFormatInfo;
struct Dn2CppFieldInfo;
struct Dn2CppMethodInfo;
struct Dn2CppParamInfo;
struct Dn2CppPropInfo;
struct Dn2CppAttrInfo;
struct Dn2CppThreadLocal;
struct Dn2CppBlockingCollection;

// One enum member: its name + the constant's value, widened to int64 so any
// underlying width fits. The per-enum table is pre-sorted by unsigned underlying
// magnitude at emit time (matching .NET's Enum.GetNames/GetValues ordering).
struct Dn2CppEnumMember { const char* name; int64_t value; };

constexpr uint8_t DN2CPP_METHOD_PRESERVABILITY_UNKNOWN = 2;
constexpr int32_t DN2CPP_METHOD_NO_IL_BODY = 3;

struct Dn2CppInterfaceMethodTarget
{
    const Dn2CppTypeInfo* declaringType;
    int32_t metadataToken;
    Dn2CppMetadataHandle<Dn2CppMethodInfo> method;
    // Refusal remedies remain exact when the implementation's reflection rows are stripped.
    const char* methodName;
    uint8_t preservable; // 0: not preservable, 1: preservable; raw GVMs may be UNKNOWN
};

// A stripped virtual call only needs a declaring type, a diagnostic name
// and a preservation hint. The executable slot and the vtable keep their
// own identity. All indices count native elements, never bytes or pointers.
struct Dn2CppVirtualMethodRange
{
    const void* const* vtable;
    uint32_t first;
    uint32_t count;
};

struct Dn2CppVirtualMethodRow
{
    uint32_t owner;
    uint32_t description;
};

// The selected-method tables are cold companions to the regular dispatch
// slots. One image-wide choice per table keeps both indices full-width when
// either dictionary outgrows a 16-bit ID. No pointer tagging or byte casts.
template <typename Row>
struct Dn2CppMethodIndexRows
{
    const uint32_t* packed;
    const Row* wide;

    Row operator[](uint32_t index) const
    {
        if (packed == nullptr)
            return wide[index];
        const uint32_t pair = packed[index];
        return Row{pair & 0xffffu, pair >> 16};
    }
};

struct Dn2CppVirtualMethodDescription
{
    const char* name;
    int32_t slot;
    uint8_t preservable;
};

extern const Dn2CppVirtualMethodRange* const dn2cpp_virtual_method_ranges[];
extern const int32_t dn2cpp_virtual_method_range_count;
extern const Dn2CppMethodIndexRows<Dn2CppVirtualMethodRow> dn2cpp_virtual_method_index;
extern const Dn2CppVirtualMethodDescription dn2cpp_virtual_method_descriptions[];
extern const Dn2CppTypeInfo* const dn2cpp_virtual_method_owners[];

// One hot row per implemented interface: type handle and slots (declaration order).
struct Dn2CppInterfaceEntry
{
    const Dn2CppTypeInfo* itf;
    const void** slots;
};
static_assert(sizeof(Dn2CppInterfaceEntry) == 2 * sizeof(void*), "unexpected native layout");

// Only emitted maps with method identities have a companion column. Keep it in
// the same object so identical-data folding cannot alias equal dispatch rows
// whose selected method identities differ.
template <size_t N, typename Target = const Dn2CppInterfaceMethodTarget*>
struct Dn2CppInterfaceTableWithMethods
{
    Dn2CppInterfaceEntry entries[N];
    Target targets[N];
};

struct Dn2CppInterfaceMethodTable
{
    const Dn2CppInterfaceEntry* entries;
    const Dn2CppInterfaceMethodTarget* const* targets;
    int32_t count;
    // One-based IDs. The index belongs to this exact dispatch table.
    const uint32_t* ranges;
};

struct Dn2CppInterfaceMethodRow
{
    uint32_t owner; // zero marks an unimplemented or ambiguous slot
    uint32_t method;
};

struct Dn2CppInterfaceMethodDescription
{
    const char* name;
    int32_t metadataToken;
    uint8_t preservable;
};

struct Dn2CppInterfaceMethodImage
{
    const Dn2CppTypeInfo* const* owners;
    const Dn2CppInterfaceMethodDescription* methods;
    Dn2CppMethodIndexRows<Dn2CppInterfaceMethodRow> rows;
    const uint32_t* bounds;
};

// Test membership without subtracting pointers to unrelated tables.
inline int32_t dn2cpp_interface_table_index(const Dn2CppInterfaceEntry* row,
    const Dn2CppInterfaceEntry* table, int32_t count)
{
    const auto address = reinterpret_cast<uintptr_t>(row);
    const auto start = reinterpret_cast<uintptr_t>(table);
    if (address < start)
        return -1;
    const auto delta = address - start;
    const auto index = delta / sizeof(Dn2CppInterfaceEntry);
    return delta % sizeof(Dn2CppInterfaceEntry) == 0 && index < static_cast<uintptr_t>(count)
        ? static_cast<int32_t>(index) : -1;
}

// Runtime type metadata (IL2CPP "klass" equivalent). One instance per
// managed type; boxed values and objects point at it from their header.
// Cold reflection metadata is absent for types without recorded answers.
struct Dn2CppGenericTypeMetadata;
struct Dn2CppBindingSignature;

struct Dn2CppMethodDefinitionSignature
{
    const Dn2CppBindingSignature* returnType;
    const Dn2CppBindingSignature* parameters;
    int32_t parameterCount;
};

struct Dn2CppTypeReflection
{
    Dn2CppMetadataTable<Dn2CppFieldInfo> fields;
    int32_t fieldCount;
    Dn2CppMetadataTable<Dn2CppMethodInfo> methods;
    int32_t methodCount;
    Dn2CppMetadataTable<Dn2CppMethodInfo> ctors;
    int32_t ctorCount;
    Dn2CppMetadataTable<Dn2CppPropInfo> props;
    int32_t propCount;
    Dn2CppMetadataTable<Dn2CppAttrInfo> customAttrs;
    int32_t customAttrCount;
    Dn2CppMetadataTable<Dn2CppEnumMember> enumMembers;
    int32_t enumMemberCount;
    const Dn2CppTypeInfo* const* nestedTypes;
    int32_t nestedCount;
    const char* assemblyName;
    uint32_t ilAttrs;
    int32_t metadataToken;
    const char* defaultMemberName;
    // Marshalled extent, never a copy size. Zero means the layout has no answer.
    int32_t marshalSize;
    const char* eventSourceName;
    const char* eventSourceGuid;
    const char* genericParamNames;
    // The constructor row selected by named delegate binding.
    Dn2CppMetadataHandle<Dn2CppMethodInfo> initializer;
    const Dn2CppGenericTypeMetadata* genericMetadata;
    Dn2CppMetadataTable<Dn2CppEventInfo> events;
    int32_t eventCount;
    // DN2CPP_TA_* bits: what reflective construction cannot answer from the rows.
    int32_t activation;
    // Once-only entry for a retained initializer. A reflected .cctor call runs
    // this guard even for a beforefieldinit type.
    void (*ensureInitializer)();
};

// Dn2CppTypeReflection::activation. The OMITTED bits state instance constructors the
// type declares with a body but whose rows the image omits, so a binder that finds no
// row refuses instead of answering MissingMethodException for a constructor that
// exists: the parameterless one per visibility. Constructors with arguments keep
// signature rows so the binder selects them before refusing, unless CTOR_ROWS_TRIMMED
// says the whole table is gone. UNALLOCATED marks a concrete user type no instance of which
// (for a value type, no box) the image allocates: its overrides and interface slots are
// not wired, so reflection makes no instance of it. The DECLARED_*_CCTOR bits record
// declared .cctor visibility independently of whether an initializer row or body was emitted;
// the *_CCTOR_BEFORE_*_CTOR bits record per-visibility first-declaration order; BODILESS_*
// marks zero-RVA parameterless .ctor declarations; MULTIPLE_* records >=2 same-visibility
// parameterless .ctor/.cctor declarations for ambiguity detection.
#define DN2CPP_TA_OMITTED_PUBLIC_DEFAULT_CTOR 0x1
#define DN2CPP_TA_OMITTED_NONPUBLIC_DEFAULT_CTOR 0x2
#define DN2CPP_TA_UNALLOCATED 0x4
// Permanent runtime capability refusal. Unlike UNALLOCATED, preserving methods
// or enabling hot update cannot make this type safe to instantiate/finalize.
#define DN2CPP_TA_ALLOCATION_UNSUPPORTED 0x8
#define DN2CPP_TA_DECLARED_PUBLIC_CCTOR 0x10
#define DN2CPP_TA_DECLARED_NONPUBLIC_CCTOR 0x20
#define DN2CPP_TA_PUB_CCTOR_BEFORE_PUB_CTOR 0x40
#define DN2CPP_TA_BODILESS_PUBLIC_DEFAULT_CTOR 0x80
#define DN2CPP_TA_BODILESS_NONPUBLIC_DEFAULT_CTOR 0x100
#define DN2CPP_TA_MULTIPLE_PUBLIC_DEFAULT_CTOR 0x200
#define DN2CPP_TA_MULTIPLE_NONPUBLIC_DEFAULT_CTOR 0x400
#define DN2CPP_TA_MULTIPLE_PUBLIC_CCTOR 0x800
#define DN2CPP_TA_MULTIPLE_NONPUBLIC_CCTOR 0x1000
#define DN2CPP_TA_PUB_CCTOR_BEFORE_NONPUB_CTOR 0x2000
#define DN2CPP_TA_NONPUB_CCTOR_BEFORE_PUB_CTOR 0x4000
#define DN2CPP_TA_NONPUB_CCTOR_BEFORE_NONPUB_CTOR 0x8000
#define DN2CPP_TA_MODIFIED_PUBLIC_ZERO_ARG_CTOR 0x10000
#define DN2CPP_TA_MODIFIED_NONPUBLIC_ZERO_ARG_CTOR 0x20000
#define DN2CPP_TA_FIRST_PUB_CTOR_VARARG 0x40000
#define DN2CPP_TA_FIRST_NONPUB_CTOR_VARARG 0x80000
#define DN2CPP_TA_NONPUB_CTOR_BEFORE_PUB_CTOR 0x100000
#define DN2CPP_TA_INVALID_CCTOR 0x200000
// Reflection trimming removed the constructor table of a type that declares a .ctor or
// .cctor, so no constructor query or argument binding on it can be answered from rows:
// each refuses through dn2cpp_require_metadata. The OMITTED bits still decide the
// parameterless constructor, which they describe without rows.
#define DN2CPP_TA_CTOR_ROWS_TRIMMED 0x400000
// A declared .cctor no compiled initializer runs, in an image that runs class constructors
// from runtime type handles. Its absence means the image has nothing to run.
#define DN2CPP_TA_UNRETAINED_CCTOR 0x800000
// A class layout ends at an unloaded base type.
#define DN2CPP_TA_UNRESOLVED_BASE 0x1000000

constexpr Dn2CppTypeReflection dn2cpp_empty_type_reflection{};

// Every managed object starts with a type pointer (dispatch goes
// header -> type -> vtable; no C++ virtual functions in managed layouts).
struct Dn2CppObject
{
    const Dn2CppTypeInfo* type;
};

struct Dn2CppType : Dn2CppObject
{
    // Only an externally backed metadata slot can have externalCompanion active.
    // Every managed Type returned to callers holds typeInfo at its ordinary offset.
    union
    {
        const Dn2CppTypeInfo* typeInfo;
        const Dn2CppType* externalCompanion;
    };

    constexpr Dn2CppType(Dn2CppObject header = {}, const Dn2CppTypeInfo* info = nullptr)
        : Dn2CppObject(header), typeInfo(info) {}

    struct ExternalSlot {};
    constexpr Dn2CppType(ExternalSlot, const Dn2CppType* companion)
        : Dn2CppObject{}, externalCompanion(companion) {}
};

extern const Dn2CppTypeInfo dn2cpp_type_type;

struct Dn2CppTypeObjectSlot
{
    // A real Type has a non-null managed header. Runtime-owned companions retain
    // their pre-existing address; the null-header alternative is never exposed.
    Dn2CppType value;
    constexpr Dn2CppTypeObjectSlot(const Dn2CppType* external = nullptr)
        : value(Dn2CppType::ExternalSlot{}, external) {}
    static constexpr Dn2CppTypeObjectSlot baked(const Dn2CppTypeInfo* owner)
    {
        return Dn2CppTypeObjectSlot(Dn2CppType({&dn2cpp_type_type}, owner));
    }
    const Dn2CppType** reset_external()
    {
        *this = nullptr;
        return &value.externalCompanion;
    }
    const Dn2CppType* get() const
    {
        return value.type != nullptr ? &value : value.externalCompanion;
    }

private:
    constexpr explicit Dn2CppTypeObjectSlot(Dn2CppType v) : value(v) {}
};

// ECMA variance uses 00, 01 or 10 per type parameter. The unused low pair
// 11 distinguishes a built-in date/time formatter from every legal mask.
enum Dn2CppBuiltinDateFormat : int32_t
{
    DN2CPP_DATE_FORMAT_DATETIME = 3,
    DN2CPP_DATE_FORMAT_TIMESPAN = 7,
    DN2CPP_DATE_FORMAT_DATETIMEOFFSET = 11,
    DN2CPP_DATE_FORMAT_DATEONLY = 15,
    DN2CPP_DATE_FORMAT_TIMEONLY = 19,
};

// DN2CPP_TF_ENUM selects the active member. An enum has no finalizer.
struct Dn2CppEnumOrFinalizer
{
    using Finalizer = void (*)(Dn2CppObject*);
    constexpr Dn2CppEnumOrFinalizer(Finalizer fn = nullptr) : finalizer(fn) {}

    static constexpr Dn2CppEnumOrFinalizer for_enum(const Dn2CppTypeInfo* underlying)
    {
        return Dn2CppEnumOrFinalizer(underlying);
    }

private:
    constexpr explicit Dn2CppEnumOrFinalizer(const Dn2CppTypeInfo* underlying) : enumUnderlying(underlying) {}

    union
    {
        const Dn2CppTypeInfo* enumUnderlying;
        Finalizer finalizer;
    };
    friend struct Dn2CppTypeInfo;
};

// The three Object virtuals share a read-only row only when their exact
// dispatch targets match. A null row means all three use the runtime fallback.
// Finalization remains independent, including for interpreter-owned types.
struct Dn2CppObjectOverrides
{
    using ToString = Dn2CppString* (*)(Dn2CppObject*);
    using GetHashCode = int32_t (*)(Dn2CppObject*);
    using Equals = int32_t (*)(Dn2CppObject*, Dn2CppObject*);

    ToString tostring;
    GetHashCode gethashcode;
    Equals equals;
};

// Dispatch and allocation paths read this fixed metadata without decoding.
struct Dn2CppTypeInfo
{
    // Stored names identify leaves and open definitions. A constructed type can
    // instead use its generic arguments, array shape or signature for display.
    const char* name;
    const Dn2CppTypeInfo* base;
    const void** vtable;
    const Dn2CppInterfaceEntry* interfaces;
    const Dn2CppObjectOverrides* objectOverrides;
    // Closed instantiations name their definition; open definitions point at self.
    const Dn2CppTypeInfo* genericDef;
    const Dn2CppTypeInfo* const* genericArgs;
    Dn2CppEnumOrFinalizer enumOrFinalizer;
    const Dn2CppTypeInfo* elementType;
    const void* const* rgctx;
    // Interned companion: typeof/GetType load it without a lock or allocation.
    Dn2CppTypeObjectSlot typeObject;
    // Unboxed payload extent for values; whole-object extent for references.
    // Allocation readers floor zero-sized opaque reference shells at their header.
    int32_t instanceSize;
    int32_t interfaceCount;
    int32_t flags;
    int32_t genericArgCount;
    int32_t arrayRank;
    // Open generic definitions store their variance mask; boxed date/time
    // intrinsics use a disjoint formatter ID. Other types leave this zero.
    int32_t varianceOrDateFormat;
    Dn2CppMetadataHandle<Dn2CppTypeReflection> reflectionData;

    Dn2CppTypeReflection reflection() const
    {
        return reflectionData != nullptr ? *reflectionData : dn2cpp_empty_type_reflection;
    }

    Dn2CppObjectOverrides::ToString tostring_override() const
    {
        return objectOverrides != nullptr ? objectOverrides->tostring : nullptr;
    }
    Dn2CppObjectOverrides::GetHashCode gethashcode_override() const
    {
        return objectOverrides != nullptr ? objectOverrides->gethashcode : nullptr;
    }
    Dn2CppObjectOverrides::Equals equals_override() const
    {
        return objectOverrides != nullptr ? objectOverrides->equals : nullptr;
    }

    inline const Dn2CppTypeInfo* enum_underlying() const;
    inline Dn2CppEnumOrFinalizer::Finalizer finalizer() const;
    inline void set_finalizer(Dn2CppEnumOrFinalizer::Finalizer fn);
};
static_assert(sizeof(void*) != 8 || sizeof(Dn2CppTypeInfo) <= 128,
    "The direct type metadata must fit in 128 bytes on 64-bit targets.");
static_assert(sizeof(void*) != 4 || sizeof(Dn2CppTypeInfo) <= 76,
    "The direct type metadata must fit in 76 bytes on 32-bit targets.");
static_assert(std::is_standard_layout<Dn2CppObjectOverrides>::value
    && Dn2CppIsTriviallyCopyable<Dn2CppObjectOverrides>::value,
    "Object overrides must remain a plain table of function pointers.");
static_assert(Dn2CppIsTriviallyCopyable<Dn2CppTypeInfo>::value,
    "Runtime-owned types copy the complete metadata record.");

// Dn2CppTypeInfo::varianceOrDateFormat, 2 bits per type parameter.
#define DN2CPP_VAR_NONE 0
#define DN2CPP_VAR_OUT  1   // covariant   (`out T`)
#define DN2CPP_VAR_IN   2   // contravariant (`in T`)
// Type parameters the mask can carry (int32 / 2 bits per parameter). A wider
// definition is simply not matched variantly.
#define DN2CPP_VARIANCE_MAX_PARAMS 16

// Wraps an existing positional Dn2CppTypeInfo initializer — which may stop at
// any trailing member — and sets typeObject without spelling the intervening
// zero-filled fields. Constant initialization: usable for const (.rodata) tis.
constexpr Dn2CppTypeInfo dn2cpp_ti_with_typeobject(Dn2CppTypeInfo ti, const Dn2CppType* ty)
{
    return Dn2CppTypeInfo{ ti.name, ti.base, ti.vtable, ti.interfaces, ti.objectOverrides,
        ti.genericDef, ti.genericArgs, ti.enumOrFinalizer,
        ti.elementType, ti.rgctx, ty, ti.instanceSize, ti.interfaceCount, ti.flags,
        ti.genericArgCount, ti.arrayRank, ti.varianceOrDateFormat, ti.reflectionData };
}

// Dn2CppTypeInfo::flags bits. The Godot/value-type intrinsics and most
// hand-written type-infos leave flags 0 (all false); CppEmitter sets them for the
// emitted user types, and the array type-infos carry DN2CPP_TF_ARRAY.
#define DN2CPP_TF_VALUETYPE 0x1
#define DN2CPP_TF_ENUM      0x2
#define DN2CPP_TF_INTERFACE 0x4
#define DN2CPP_TF_ABSTRACT  0x8
#define DN2CPP_TF_ARRAY     0x10
// System.Type.IsPrimitive: the 12 CLR primitives (Boolean/Char, the signed and
// unsigned 8/16/32/64-bit integers, Single/Double, IntPtr/UIntPtr). Decimal and
// enums are value types but NOT primitive, so they carry VALUETYPE without this
// bit. Set only on the hand-written primitive type-infos.
#define DN2CPP_TF_PRIMITIVE 0x20
// System.Type.IsGenericTypeDefinition: set only on the synthetic open-generic
// definition type-infos CppEmitter emits for GetGenericTypeDefinition()/
// MakeGenericType. Closed instantiations carry genericArgCount > 0 instead.
#define DN2CPP_TF_GENERICDEF 0x40
// Generic variance: set on a generic open-definition type-info whose single type
// parameter is covariant (`out` — IEnumerable<out T>, IReadOnlyList<out T>, …).
// Lets dn2cpp_isinst / dn2cpp_resolve_interface match a closed I<Derived> where
// I<Base> is requested. The COMPATIBILITY bit — a type-info built against the
// older layout (a hot-update base image) still matches covariantly through it;
// DN2CPP_TF_VARIANT + the variance mask are what the general paths gate on.
#define DN2CPP_TF_COVARIANT 0x80
// System.Type.IsSealed: cannot be derived from. In .NET every value type, enum,
// delegate, array, sealed class and static (abstract+sealed) class carries the
// metadata Sealed bit; object, interfaces and open/abstract classes do not.
#define DN2CPP_TF_SEALED 0x100
// System.Type.IsByRefLike: a ref struct (IsByRefLikeAttribute — Span<T>, ref structs).
// Set from ClassInfo.IsByRefLike on the emitted struct type-infos.
#define DN2CPP_TF_BYREFLIKE 0x200
// System.Type.IsNested: declared inside another type (metadata DeclaringType
// present). Set by CppEmitter from the type definition; the hand-written
// type-infos are all top-level and leave it clear.
#define DN2CPP_TF_NESTED 0x400
// Delegate types (MulticastDelegate-derived). Lets dn2cpp_object_gethashcode /
// dn2cpp_object_equals recognize a delegate instance and dispatch the
// chain-aware delegate hash/equality (delegates never wire the gethashcode/
// equals type-info slots — their BCL overrides are not transpiled).
#define DN2CPP_TF_DELEGATE 0x800
// Generic variance, generalized: set on an open-definition type-info whose IL declares
// ANY `in`/`out` type parameter, at any arity and in either direction — the pre-filter
// for reading the variance mask. A covariant single-parameter def carries both this and
// DN2CPP_TF_COVARIANT.
#define DN2CPP_TF_VARIANT 0x1000
// reflection trimming removed this type's field, method and property tables. The bit
// is what makes the strip honest: from the tables alone a stripped type and a
// genuinely member-less one are indistinguishable, so a reflection read would
// otherwise answer an EMPTY member list. Every member-metadata entry point tests it
// and throws a catchable PlatformNotSupportedException naming the type and the
// remedy. Only field rows a backend named remain, and they answer nothing but
// an exact-name GetField. The base-chain walkers must test it AT EVERY LEVEL — a
// stripped base is how inherited members go missing unnoticed. The constructor table
// has its own marker (DN2CPP_TA_CTOR_ROWS_TRIMMED), so GetConstructor(s) /
// Activator.CreateInstance must not consult this bit; nor may anything outside
// reflection (name, base, interfaces, layout, vtable, assembly, Type object, enum
// members and the ToString/Equals/GetHashCode/Finalize slots).
#define DN2CPP_TF_METADATA_STRIPPED 0x2000
// Set on an enum type-info whose CLR definition carries [FlagsAttribute]. The
// emitter stamps it (the attribute is a custom attribute, invisible to the CLR
// TypeAttributes bits), and dn2cpp_enum_format reads it to decide whether the "G"
// format specifier decomposes into flag names ([Flags]) or reports a single member
// name / decimal value (a plain enum) — exactly .NET's Enum.Format branch.
#define DN2CPP_TF_FLAGS 0x4000
// Set on the abstract System.Array type-info alone. Every array derives from
// System.Array, but array type-infos carry base=nullptr, so a base-chain walk from
// an array never reaches it; dn2cpp_isinst recognizes the cast target through this
// bit instead, as it recognizes System.Object through dn2cpp_object_type.
#define DN2CPP_TF_SYSTEM_ARRAY 0x8000
// Set on the six NON-generic interface type-infos every array implements: the
// collection trio System.Collections.{IEnumerable,ICollection,IList} and the
// structural/clone trio System.{ICloneable,IStructuralComparable,IStructuralEquatable}.
// An array's interface-dispatch map is wired only when an array of its element is
// actually USED as a collection, so a bare `(array) is IList` on an un-enumerated
// array would meet an empty interface table and answer False. dn2cpp_isinst matches
// an array source against a target carrying this bit directly, independent of the
// map: every array implements all six. The flag governs the TYPE TEST only; the map
// still governs dispatch.
#define DN2CPP_TF_ARRAY_ITF 0x10000
// Set on the GENERIC-definition type-info of the five collection interfaces an
// SZArray implements over its element: System.Collections.Generic.{IEnumerable`1,
// ICollection`1,IList`1,IReadOnlyList`1,IReadOnlyCollection`1}. An SZArray of E
// implements I<T> when E is array-element-compatible with T (dn2cpp_array_elem_covariant:
// identity, reference covariance, or the CLR primitive/enum equivalence — int[] is
// IList<uint> True, is IList<long> False; string[] is IEnumerable<object> True, int[]
// is not). A MULTIDIM array implements NONE of these (int[2,2] is IList<int> False), so
// the isinst arm gates on rank == 1. Read off the closed instantiation's genericDef, so
// one stamp per definition covers every close. Like DN2CPP_TF_ARRAY_ITF, this governs
// the type test only; dispatch stays with the lazy map.
#define DN2CPP_TF_ARRAY_GEN_ITF 0x20000
// Set on the SZArrayEnumerable<object> wrapper's type-info alone — the class the
// shared reference-element array dispatch table forwards into. Reference elements
// share one C++ layout, so this wrapper's closed-generic interface rows are
// element-erased: dn2cpp_resolve_interface_walk lets them service a request for ANY
// all-reference-argument instantiation of the same definition. DISPATCH only; the
// isinst/castclass walks never read it, so type tests keep the exact/variant rules.
// Never stamp it on a type whose members read a type argument's layout — a
// value-typed argument is exactly what the erased rows cannot serve, and the walk
// arm rejects one for that reason.
#define DN2CPP_TF_REF_ERASED_ITF 0x40000
// The emitter could not model this value type's CLR layout extent, so its
// instanceSize is meaningless. Set only on an OPAQUE value-type shell — a type
// reached by a type token alone, with no emitted field layout — whose extent model
// returned "unknown". A shell WITH a model is padded to it so sizeof() tells the
// truth; this bit covers the residue where there is nothing to pad to. Same
// argument as DN2CPP_TF_METADATA_STRIPPED: from the number alone an unpadded shell
// (sizeof 1) is indistinguishable from a genuinely field-less struct, so the
// alternative to the bit is Unsafe.SizeOf<T>() answering 1 where .NET lays out 16.
// Every reader that turns instanceSize into a number or a stride MANAGED code
// observes calls dn2cpp_require_layout, which throws a catchable
// PlatformNotSupportedException. The pure allocation readers (exception/box/clone
// sizing) must NOT consult it: an opaque shell has no fields for emitted code to
// touch, so allocating exactly the representation is correct.
#define DN2CPP_TF_LAYOUT_UNKNOWN 0x80000
// The two marshalling verdicts. Two bits and not one because they carry different
// exceptions, and merging them would make one of the two a lie:
//   - NOT_MARSHALABLE is what .NET ITSELF refuses — an auto-layout value type
//     (DateTime, DateTimeOffset, every enum) or one holding a field with no
//     unmanaged form. Raises .NET's own ArgumentException with .NET's message.
//   - MARSHAL_INEXACT is a type .NET ANSWERS for and dn2cpp cannot: a bool field is
//     4 bytes unmanaged and 1 here, a char 1 unmanaged and 2 here, a [MarshalAs]
//     descriptor rewrites the form wholesale. Raises the catchable
//     PlatformNotSupportedException — a DECLARED divergence, not a claim about .NET.
// Stamped on value types only: a reference type is refused by the absence of
// DN2CPP_TF_VALUETYPE, a closed generic by its genericArgCount, and a primitive is
// answered from a fixed table — all three asked ahead of these bits.
// dn2cpp_marshal_require_size is the single point every reader goes through.
#define DN2CPP_TF_NOT_MARSHALABLE 0x100000
#define DN2CPP_TF_MARSHAL_INEXACT 0x200000
// A shared-generics CANONICAL type-info: an instantiation over the emitter's
// placeholder arguments ($CnRef, $CnInt32, …), minted so one shared body can
// dispatch for every member of its sharing group. Not a CLR type — no managed
// program can name it, no instance carries it — and the only place it is reachable
// from managed code is an interface table, where each real closed-generic row is
// followed by an ALIAS row carrying the canonical handle over the same slots.
//
// Those alias rows are load-bearing for DISPATCH and for the type tests a shared
// body performs against a canonical handle, so no walk in dn2cpp_casts.cpp may skip
// them. What must skip them is the opposite reader: the ones handing the row's type
// OUTWARD as a managed Type — Type.GetInterfaces() / FindInterfaces() — where the
// alias is a row .NET does not have and a consumer would see types that do not exist.
#define DN2CPP_TF_SHARED_CANON 0x400000
// This reference type's C++ representation may not be copied BITWISE, so
// Object.MemberwiseClone refuses it. Stamped on the hand-written runtime structs
// that live on the NATIVE heap, or that embed rather than point at state whose
// ownership is singular: a std::mutex / std::condition_variable (copying one is UB,
// and two independent locks are not the one shared lock a shallow copy gives you),
// a std::thread the copy would become a second joiner of, or a process-wide
// registry slot the copy would decrement twice.
//
// A BIT rather than the absence of an instanceSize, because those are different
// facts: extent 0 means "nobody stated this type's extent", this means "the extent
// is known and copying it anyway is wrong". Both throw, with different messages.
//
// Real .NET clones all of these, so this is a DECLARED dn2cpp divergence. Closing
// it needs a per-type clone hook that rebuilds the native half — not an extent
// stamp, and not a freshly constructed primitive: .NET's shallow copy SHARES the
// original's internal lock object.
#define DN2CPP_TF_NO_SHALLOW_CLONE 0x800000
// A runtime-instantiation TEMPLATE: a canonical instantiation (SHARED_CANON is
// also set) whose metadata IS emitted — vtable, member tables, interface rows —
// because dn2cpp_type_make_generic clones it for an instantiation the AOT image
// lacks (see Dn2CppRuntimeTemplate). Still not a CLR type: the clone strips both
// bits, stamps the real argument vector and fills the rgctx table the shared
// bodies read through the receiver's type-info.
#define DN2CPP_TF_RUNTIME_TEMPLATE 0x1000000
// A runtime-SYNTHESIZED instantiation: a clone dn2cpp_type_make_generic minted
// from a template row. Its base chain interns onto the AOT type-info wherever
// the image carries that instantiation (pointer-comparing walks demand the one
// type-info), so the chain cannot anchor the clone's shared bodies: an AOT base
// is monomorphic (rgctx null) or a shared world whose slot order is its own.
// dn2cpp_rgctx routes a flagged receiver to the clone's per-level tables.
#define DN2CPP_TF_RUNTIME_SYNTH 0x2000000
// The runtime-minted synthetic type of an EqualityComparer<T>.Default singleton
// (dn2cpp_default_equality_comparer). A BIT rather than a registry lookup because
// the non-generic comparer dispatch asks "is this the default comparer?" once per
// element; nothing but that mint stamps it.
#define DN2CPP_TF_DEFAULT_EQ_COMPARER 0x4000000
// A type-info the hot-update loader built for a patch type. A patch type overrides
// no generic virtual method, so a generic virtual dispatcher, which selects on
// exact AOT type-infos, runs such a receiver as its nearest AOT ancestor.
#define DN2CPP_TF_PATCH 0x8000000
// Every method this level declares under the name of a gated System.Object member
// (the gated rows of g_meta_members in dn2cpp_system_reflection.cpp, whose names
// CoreIntrinsics.IsObjectMemberRowName lists) has a method row, so an Object or
// ValueType row reached through this level is never one an unseen override
// replaces. An unbound runtime exception with no such declaration qualifies too;
// stripped and patch levels never carry it.
#define DN2CPP_TF_OBJECT_MEMBER_ROWS 0x10000000

// A synthetic open definition can resolve enclosing visibility without retaining
// declaring-type objects. Its own raw TypeAttributes still describe the member.
#define DN2CPP_TF_HIDDEN_ENCLOSING 0x20000000
// A metadata-only method parameter, never an allocation or dispatch type.
#define DN2CPP_TF_GENERICPARAM 0x40000000
// Rank-one non-SZ arrays use a different layout and identity than T[].
#define DN2CPP_TF_NON_SZ_ARRAY (-2147483647 - 1)

inline const Dn2CppTypeInfo* Dn2CppTypeInfo::enum_underlying() const
{
    return (flags & DN2CPP_TF_ENUM) != 0 ? enumOrFinalizer.enumUnderlying : nullptr;
}

inline Dn2CppEnumOrFinalizer::Finalizer Dn2CppTypeInfo::finalizer() const
{
    return (flags & DN2CPP_TF_ENUM) == 0 ? enumOrFinalizer.finalizer : nullptr;
}

inline bool dn2cpp_type_has_name(const Dn2CppTypeInfo* ti)
{
    return ti != nullptr && (ti->name != nullptr || ti->arrayRank == -3
        || (ti->arrayRank != 0 && ti->elementType != nullptr)
        || (ti->genericDef != nullptr && ti->genericDef->name != nullptr && ti->genericArgCount > 0));
}

std::string dn2cpp_diagnostic_type_name(const Dn2CppTypeInfo* ti, const char* fallback = "?");
std::string dn2cpp_reflection_root_name(const Dn2CppTypeInfo* ti);

// Signature-only companions have no array/layout flags. Negative ranks are
// reserved for their discriminator; real array ranks remain strictly positive.
inline int32_t dn2cpp_signature_kind(const Dn2CppTypeInfo* ti)
{
    return ti != nullptr && ti->arrayRank < 0 ? -ti->arrayRank : 0;
}

// Pointer and function-pointer elements store native words, even though their
// reflection Types are not value types. An array element itself is a reference.
inline bool dn2cpp_has_signature_array_element(const Dn2CppTypeInfo* type)
{
    while (type != nullptr && (type->flags & DN2CPP_TF_ARRAY) != 0)
        type = type->elementType;
    return dn2cpp_signature_kind(type) != 0;
}

inline bool dn2cpp_array_element_is_reference(const Dn2CppTypeInfo* element)
{
    return element != nullptr && dn2cpp_signature_kind(element) == 0
        && (element->flags & DN2CPP_TF_VALUETYPE) == 0;
}

// Rank-one non-SZ arrays use the MD payload; rank alone cannot select a layout.
inline bool dn2cpp_is_md_array(const Dn2CppTypeInfo* t)
{
    return t != nullptr && (t->flags & DN2CPP_TF_ARRAY) != 0
        && (t->arrayRank > 1 || (t->flags & DN2CPP_TF_NON_SZ_ARRAY) != 0);
}

inline bool dn2cpp_is_sz_array(const Dn2CppTypeInfo* t)
{
    return t != nullptr && (t->flags & DN2CPP_TF_ARRAY) != 0 && !dn2cpp_is_md_array(t);
}

// Ordinary shared bodies use the actual closed base's layout through a
// synthesized receiver; template bodies select their source layout separately.
const void* const* dn2cpp_rgctx_synth(const Dn2CppTypeInfo* t, const Dn2CppTypeInfo* genericDef);
// Template sources of one definition can retain different slot layouts.
const void* const* dn2cpp_rgctx_template(const Dn2CppTypeInfo* t, const Dn2CppTypeInfo* source);
// Receiver is non-null and its own generic definition did not match.
DN2CPP_NOINLINE const void* const* dn2cpp_rgctx_inherited(const Dn2CppTypeInfo* t,
    const Dn2CppTypeInfo* genericDef);

// The runtime-generic-context table of the base-chain level whose generic
// definition matches `genericDef` — a shared canonical body derives its context
// from the receiver's dynamic type at the DECLARING class's level (the receiver
// may be a derived type whose own rgctx belongs to a different definition).
// Small and inlinable: shared-body prologues run it once per call.
static inline const void* const* dn2cpp_rgctx(const Dn2CppTypeInfo* t, const Dn2CppTypeInfo* genericDef)
{
    if (t == nullptr)
        return nullptr;
    // Receiver's own level: one compare — a synthesized clone's own table sits
    // in its type-info too, so only BASE levels take the side lookup.
    if (t->genericDef == genericDef)
        return t->rgctx;
    return dn2cpp_rgctx_inherited(t, genericDef);
}

// Consume the declaring type a null-bound reflection delegate supplied for its
// first shared-body rgctx prologue. A missing or unmatched context faults.
const void* const* dn2cpp_null_receiver_rgctx(const Dn2CppTypeInfo* genericDef,
    const Dn2CppTypeInfo* source = nullptr);

// A managed WaitHandle owns its SafeWaitHandle association in the object itself.
// Every emitted subclass inherits this prefix, so collecting the owner also removes
// the only lookup path to the association; no native pointer-keyed registry can alias
// a later object that reuses the same address. Growing this prefix is an ABI change —
// bump AbiContract.LayoutPolicyVersion when its layout changes.
struct Dn2CppWaitHandle : Dn2CppObject
{
    // A SafeWaitHandle or the native event owned by an emitted EventWaitHandle subclass.
    Dn2CppObject* association;
};

// A boxed value type's payload sits immediately after the object header. Used by
// the tostring/gethashcode/equals slot wrappers a value type wires on
// its own type-info.
template <typename T>
inline const T* dn2cpp_boxed(const Dn2CppObject* o)
{
    return reinterpret_cast<const T*>(o + 1);
}

// The length or a lower bound of an array, or the length of a string. A type of its own tells
// the compiler that a store to an int32_t element or field cannot change one.
enum Dn2CppLength : int32_t {};

// .NET string: UTF-16 code units. `length` is the code-unit count (matching
// `System.String.Length`). `chars` is NUL-terminated for convenience but the
// terminator is not counted in `length`. It addresses static data in a literal and
// the string's own block, right behind this header, in a string built at run time.
struct Dn2CppString : Dn2CppObject
{
    Dn2CppLength length;
    const char16_t* chars;
};

// Checks the part of a managed string that can be trusted without knowing the
// backing buffer's allocation extent. A corrupt string is an invariant failure,
// not a managed exception: diagnostic paths call this before deriving an
// allocation size from the object.
void dn2cpp_validate_string_shape(Dn2CppString* s);

// The trace captured when an exception was thrown: a tag plus the entries,
// innermost first, allocated at the exact needed size in pointer-free
// (atomic) GC memory — the entries are code addresses or rodata string
// literals, neither of which the collector must scan — and kept alive by the
// exception object's `trace` reference. Two frame kinds:
//   kind 0 — per-frame function ENTRY addresses (void*) from the PAL
//     backtrace (its contract; a frame whose entry the platform could not
//     derive is null). Resolution to names — an exact match against the
//     method table, never a nearest-below guess — happens lazily at render
//     time (Exception.StackTrace / the unhandled report), never at throw.
//   kind 1 — shadow-stack frame names (const char*, the emitter-stamped
//     rodata literals recorded by Dn2CppShadowFrame guards). Already names;
//     nothing to resolve at render. `dropped` counts the innermost frames
//     the shadow stack's capacity could not store at capture — recorded so
//     the render can say the trace is truncated instead of silently starting
//     mid-stack.
struct Dn2CppExcTrace
{
    int32_t kind;     // 0 = entries, 1 = shadow names, 2 = GC-scanned serialized trace wrapper
    int32_t dropped;  // kind 1: innermost frames lost to shadow-stack capacity at capture
    int32_t count;
    void* entries[1]; // trailing array: dn2cpp_alloc_atomic'd at count entries, innermost first
};

// A message-carrying managed exception object: the object header plus message,
// inner, HResult (seeded to the runtime type's default or COR_E_EXCEPTION,
// overwritten by a managed ctor) and the trace captured at throw (null until
// then, so an un-thrown exception's StackTrace is null as in real .NET).
// Every exception inherits this prefix; specialized runtime slots precede user fields.
// INVARIANT: growing this prefix is an ABI change — bump
// AbiContract.LayoutPolicyVersion so a hot-update BPI built against the old layout
// is rejected at load.
struct Dn2CppExceptionObject : Dn2CppObject
{
    Dn2CppString* message;
    Dn2CppObject* inner;
    int32_t hresult;
    const Dn2CppExcTrace* trace;
    Dn2CppString* helpLink;
    Dn2CppObject* data;
    Dn2CppString* source;
    Dn2CppString* throwAssembly;
};

struct Dn2CppArrayRef;

// AggregateException subclasses place user fields after the snapshot and wrapper.
// Changing this prefix requires an AbiContract.LayoutPolicyVersion bump.
struct Dn2CppAggregateExceptionObject : Dn2CppExceptionObject
{
    Dn2CppArrayRef* innerExceptions;
    Dn2CppObject* innerWrapper;
};

// Group arrays exceeding this capacity are refused rather than truncated:
// truncation would punctuate a large number in the wrong places.
#define DN2CPP_MAX_GROUP_SIZES 4

// Culture-aware numeric formatting data. Models the subset of
// System.Globalization.NumberFormatInfo that drives number/currency/percent
// rendering: separators, signs, the NaN/Infinity symbols, and the .NET
// currency/percent positive/negative *pattern indices* (laid out by
// dn2cpp_lay_pattern). Both the IFormatProvider-bearing CultureInfo and
// NumberFormatInfo managed types lower to a `const Dn2CppNumberFormatInfo*`.
struct Dn2CppNumberFormatInfo
{
    // A managed CultureInfo subclass has a type handle in this position.
    // Only native payloads may read or populate the wrapper slots below.
    static const char nativeTag;
    const void* const marker = &nativeTag;
    struct Wrappers
    {
        mutable Dn2CppObject* culture = nullptr;
        mutable Dn2CppObject* number = nullptr;
        Wrappers() = default;
        // A copy has its own identity. Do not read concurrently populated slots.
        Wrappers(const Wrappers&) {}
    } wrappers;

    Dn2CppString* numberDecimal;     // NumberDecimalSeparator
    Dn2CppString* numberGroup;       // NumberGroupSeparator
    // NumberGroupSizes. Currency and percent use independent arrays because a
    // numbering-system override can change only one axis.
    // Semantics: the sizes are consumed RIGHT to LEFT — groupSizes[0] digits, then
    // [1], and the LAST element repeats for everything further left. A trailing 0
    // means STOP, not "repeat nothing": [3,0] renders 123456789012345 as
    // 123456789012,345 where [3] renders 123,456,789,012,345. 0 is legal only as the
    // last element, and groupSizeCount == 0 means no grouping at all. ICU's
    // algorithmic numbering sentinel -1 is preserved and rejected by rendering.
    int8_t groupSizes[DN2CPP_MAX_GROUP_SIZES];
    int8_t groupSizeCount;
    int8_t currencyGroupSizes[DN2CPP_MAX_GROUP_SIZES];
    int8_t currencyGroupSizeCount;
    int8_t percentGroupSizes[DN2CPP_MAX_GROUP_SIZES];
    int8_t percentGroupSizeCount;
    int32_t numberDigits;           // NumberDecimalDigits
    int32_t percentDigits;          // PercentDecimalDigits
    int32_t numberNegPattern;       // NumberNegativePattern (0..4)
    Dn2CppString* positiveSign;      // PositiveSign
    Dn2CppString* negativeSign;      // NegativeSign
    Dn2CppString* nan;               // NaNSymbol
    Dn2CppString* posInf;            // PositiveInfinitySymbol
    Dn2CppString* negInf;            // NegativeInfinitySymbol
    Dn2CppString* percentSymbol;     // PercentSymbol
    Dn2CppString* perMilleSymbol;    // PerMilleSymbol
    Dn2CppString* percentDecimal;    // PercentDecimalSeparator
    Dn2CppString* percentGroup;      // PercentGroupSeparator
    int32_t percentPosPattern;       // PercentPositivePattern (0..3)
    int32_t percentNegPattern;       // PercentNegativePattern (0..11)
    Dn2CppString* currencySymbol;    // CurrencySymbol
    Dn2CppString* currencyDecimal;   // CurrencyDecimalSeparator
    Dn2CppString* currencyGroup;     // CurrencyGroupSeparator
    int32_t currencyDigits;          // CurrencyDecimalDigits
    int32_t currencyPosPattern;      // CurrencyPositivePattern (0..3)
    int32_t currencyNegPattern;      // CurrencyNegativePattern (0..16)
    Dn2CppString* cultureName;       // CultureInfo.Name ("" for invariant / plain NumberFormatInfo)
    Dn2CppString* cultureRealName;   // CultureInfo.ToString, including any alternate sort
    // CultureInfo.LCID. 127 (0x7F) for the invariant culture; the real Windows LCID
    // for a culture the table carries; 4096 (LOCALE_CUSTOM_UNSPECIFIED) for one it
    // does not — which is also what real .NET answers for a culture it can
    // materialize but has no LCID for, so the two cases agree honestly.
    int32_t lcid;
    // CultureInfo.IsNeutralCulture — 1 for a language-only culture ("en", "az-Latn"),
    // 0 for a specific one and for the invariant culture (.NET reports the invariant
    // culture as SPECIFIC, which is why the zero default is also the right one).
    int32_t isNeutralCulture;
    // 1 when this instance was minted through the NumberFormatInfo surface
    // (`new NumberFormatInfo()` / NumberFormatInfo.InvariantInfo), 0 for a
    // culture. Read by dn2cpp_nfi_wrap to recover the managed identity of a
    // value whose static type was lost before it escaped
    // into an `object` context. Zero-init covers cultures.
    int32_t isNfi;
    // A custom CultureInfo can have valid identity without numeric data.
    // Identity operations and cloning do not force its NumberFormat getter.
    int32_t missingNumberFormat;
    // Culture instances own their lazy or assigned NFI; immutable culture-data
    // cache entries never share this slot with writable constructor results.
    const Dn2CppNumberFormatInfo* numberFormat;
    int32_t isReadOnly;
};

// A CultureInfo / NumberFormatInfo escaped into an `object` context.
// The intrinsic representation of those managed types is the HEADERLESS
// `const Dn2CppNumberFormatInfo*` above, so the escape must allocate a real
// managed object around the pointer — an object-generic consumer (ToString
// dispatch, GetType, equality, object[]) would otherwise misread the struct's
// first field as the type header and jump through literal-pool data.
// Wrappers are interned per (pointer, type identity), so reference equality
// across two escapes of the same culture behaves like .NET's.
struct Dn2CppNfiBox : Dn2CppObject
{
    const Dn2CppNumberFormatInfo* nfi;
};

// Shared runtime type headers for the wrapped forms (the same pattern as
// dn2cpp_stacktrace_type: typeof/isinst/castclass on these classes name the
// SAME symbols the wrapper carries, so GetType()==typeof(CultureInfo) holds).
extern const Dn2CppTypeInfo dn2cpp_cultureinfo_type;
extern const Dn2CppTypeInfo dn2cpp_numberformatinfo_type;
extern const Dn2CppTypeInfo dn2cpp_textinfo_type;

// DN2CPP_NFI_KIND_*: the ESCAPE SITE's static managed type, deciding the
// wrapper's identity. PROVIDER (an unknown static type)
// resolves at run time through Dn2CppNumberFormatInfo::isNfi.
#define DN2CPP_NFI_KIND_CULTURE  0
#define DN2CPP_NFI_KIND_NFI      1
#define DN2CPP_NFI_KIND_PROVIDER 3

// object <- culture escape: interned wrapper allocation (null passes through;
// a value that is already a wrapper passes through unchanged).
Dn2CppObject* dn2cpp_nfi_wrap(const Dn2CppNumberFormatInfo* n, int32_t kind);
Dn2CppObject* dn2cpp_nfi_clone(const Dn2CppNumberFormatInfo* n, int32_t kind);
// culture <- object: total and tolerant — null stays null, a wrapper yields its
// inner pointer, anything else is returned as-is (a raw pointer that flowed
// through an erased context; the probe is a value compare, never a dereference
// through the misread header).
const Dn2CppNumberFormatInfo* dn2cpp_nfi_unwrap(Dn2CppObject* o);
// Numeric formatting consumes the payload; a managed provider keeps its own identity.
void dn2cpp_set_format_provider_dispatch(const Dn2CppTypeInfo* interfaceType, int32_t slot);
const Dn2CppNumberFormatInfo* dn2cpp_format_provider_nfi(Dn2CppObject* provider);
const Dn2CppNumberFormatInfo* dn2cpp_format_provider_nfi(Dn2CppObject* provider,
    const Dn2CppTypeInfo* interfaceType, int32_t slot);
Dn2CppObject* dn2cpp_format_provider_get_format(Dn2CppObject* provider, Dn2CppType* requested,
    const Dn2CppTypeInfo* interfaceType, int32_t slot);
// castclass/isinst with an NFI-mapped target type: a wrapper is matched by
// kind (PROVIDER accepts CultureInfo and NumberFormatInfo, as the interface
// does) and unwrapped; a non-wrapper object falls back to the generic
// dn2cpp_castclass/dn2cpp_isinst against `fallbackTi` (the target's emitted
// type-info), preserving the pre-wrapper behavior for real objects.
const Dn2CppNumberFormatInfo* dn2cpp_nfi_castclass(Dn2CppObject* o, int32_t kind,
                                                   const Dn2CppTypeInfo* fallbackTi);
const Dn2CppNumberFormatInfo* dn2cpp_nfi_isinst(Dn2CppObject* o, int32_t kind,
                                                const Dn2CppTypeInfo* fallbackTi);

// ---- Managed Assembly and Module references --------------------------------
// RuntimeAssembly and RuntimeModule are interned by defining assembly name and
// kind. Managed slots, byrefs and object arrays all hold the managed reference.

// The public abstract shells: never an instance's header word (instanceSize 0),
// carried so typeof(Assembly)/typeof(Module) and isinst/castclass name a real
// identity the box's base chain reaches.
extern Dn2CppTypeInfo dn2cpp_assembly_type;
extern const Dn2CppTypeInfo dn2cpp_module_type;
// The box header identities (base = the shell above).
extern Dn2CppTypeInfo dn2cpp_runtime_assembly_type;
extern const Dn2CppTypeInfo dn2cpp_runtime_module_type;

#define DN2CPP_ASM_KIND_ASSEMBLY 0
#define DN2CPP_ASM_KIND_MODULE   1

// Materialize managed identity from a native registry name (null passes through).
Dn2CppObject* dn2cpp_asm_wrap(const char* h, int32_t kind);
// Read the registry key from a managed runtime Assembly or Module.
const char* dn2cpp_asm_name(Dn2CppObject* o);
// Assembly/Module <- object: total and tolerant — null stays null, a wrapper
// yields its inner handle, anything else is returned as-is (a raw handle that
// flowed through an erased context; the probe is intern-chain membership, never
// a dereference).
const char* dn2cpp_asm_unwrap(Dn2CppObject* o);
// castclass/isinst with an Assembly/Module target type: a wrapper is matched by
// kind and unwrapped; anything else falls back to the generic
// dn2cpp_castclass/dn2cpp_isinst against `fallbackTi` (the target's type-info),
// preserving the proper InvalidCastException/null for real objects.
const char* dn2cpp_asm_castclass(Dn2CppObject* o, int32_t kind,
                                 const Dn2CppTypeInfo* fallbackTi);
const char* dn2cpp_asm_isinst(Dn2CppObject* o, int32_t kind,
                              const Dn2CppTypeInfo* fallbackTi);

// Reflection field metadata. One entry per declared field in a type's
// Dn2CppTypeInfo::fields table; a DN2CPP_TF_METADATA_STRIPPED type keeps only
// the fields declared under names a backend named. getter/setter are
// CppEmitter-generated thunks that do the typed access + box/unbox.
// A packed static reference can share its operations across ordinary
// process-wide slots with the same C++ storage type.
struct Dn2CppBindingSignature;

struct Dn2CppStaticReferenceAccess
{
    Dn2CppObject* (*load)(const void*);
    void (*store)(void*, Dn2CppObject*);
};

struct Dn2CppFieldInfo
{
    const char* name;
    const Dn2CppTypeInfo* declaringType;
    const Dn2CppTypeInfo* fieldType;
    int32_t attrs;                       // DN2CPP_FLDA_* bits
    Dn2CppObject* (*getter)(Dn2CppObject* obj);
    void (*setter)(Dn2CppObject* obj, Dn2CppObject* value);
    // Custom attributes applied to this field; 0-fill trailing convention.
    Dn2CppMetadataTable<Dn2CppAttrInfo> customAttrs;
    int32_t customAttrCount;
    // Raw ECMA FieldAttributes word (FieldInfo.Attributes/IsSpecialName) + the
    // field's metadata token. 0-fill trailing convention (0 when unrecorded).
    int32_t ilAttrs;
    int32_t metadataToken;
    // The constant of a LITERAL row that has no storage to thunk-read, widened
    // to int64 (an enum member's value — the rows CppEmitter emits for enum
    // type-infos). getter/setter stay null; dn2cpp_fieldref_get_value boxes
    // this as the declaring enum instead of throwing, so GetField(name)
    // .GetValue(null) answers like real .NET (the Newtonsoft EnumUtils path).
    // Same trailing 0-fill convention — non-enum rows leave it 0 and keep the
    // null-thunk InvalidOperationException behavior.
    int64_t literalValue;
    // Pointer fields validate and unwrap their value before an initonly refusal.
    // Other fields use fieldType; hand-written rows leave this callback null.
    Dn2CppObject* (*valueCheck)(Dn2CppObject* value);
    // Signature arrays retain their full element identity independently of the
    // reference ABI used by getter/setter thunks.
    const Dn2CppBindingSignature* reflectionSignature;
    // Both pointers are present together. The ordinary entry points above,
    // literals, thread statics and runtime-owned rows leave them null.
    void* staticSlot;
    const Dn2CppStaticReferenceAccess* staticAccess;
};

// Dn2CppFieldInfo::attrs bits. PUBLIC/PRIVATE mirror the CLR field
// accessibility (internal/protected set neither bit); STATIC marks a static
// field; INITONLY a C# readonly field (FieldAttributes.InitOnly); LITERAL a
// const (FieldAttributes.Literal — no storage, GetValue/SetValue thunks null).
#define DN2CPP_FLDA_STATIC   0x1
#define DN2CPP_FLDA_PUBLIC   0x2
#define DN2CPP_FLDA_PRIVATE  0x4
#define DN2CPP_FLDA_INITONLY 0x8
#define DN2CPP_FLDA_LITERAL  0x10

// A reflected field handle: a managed object wrapping a Dn2CppFieldInfo* table
// entry. Backs System.Reflection.FieldInfo (its header type is
// dn2cpp_fieldinfo_type, distinct from a Type's dn2cpp_type_type).
//
// reflectedType (here and on Dn2CppMethodRef/Dn2CppPropRef) models
// MemberInfo.ReflectedType: the type the member was OBTAINED THROUGH, which for
// an inherited member differs from declaringType — .NET's
// `typeof(D).GetMethod(m) == typeof(Base).GetMethod(m)` is false for that
// reason, and handles intern per (row, reflectedType) to match. Normalized at
// mint time: a Type-query mint stamps the queried type, every other mint passes
// null and the minter substitutes the row's declaringType — never null after
// minting, so equality is a plain pointer compare. That normalization is .NET's
// own observable behaviour: its member cache is keyed (declaring, reflected), and
// a non-query mint (delegate.Method, GetBaseDefinition,
// GetGenericMethodDefinition) hands back the same instance as the declaring-type
// query.
struct Dn2CppFieldRef : Dn2CppObject
{
    Dn2CppMetadataHandle<Dn2CppFieldInfo> field;
    const Dn2CppTypeInfo* reflectedType;
    // A static initonly accessor refuses subsequent stores before value conversion.
    std::atomic<bool> initOnlyAccessed{false};
};

// Reflection parameter metadata. One entry per parameter in a method's
// Dn2CppMethodInfo::parameters table. Position is the array index; name is the
// source parameter name (or null when the metadata carries none).
struct Dn2CppBindingSignature;

struct Dn2CppParamInfo
{
    const Dn2CppTypeInfo* paramType;
    const char* name;
    // Custom attributes applied to this parameter; 0-fill trailing convention.
    Dn2CppMetadataTable<Dn2CppAttrInfo> customAttrs;
    int32_t customAttrCount;
    // Raw ECMA ParameterAttributes word (ParameterInfo.Attributes/IsOptional).
    // 0-fill trailing convention (0 == ParameterAttributes.None when unrecorded,
    // which is also the correct answer for a parameter with no Param row).
    int32_t ilAttrs;
    // Signature custom modifiers. A null vector with a zero count is a real empty
    // answer only when customModifiersKnown is set; hand-written/legacy rows
    // zero-fill it and the reflection API fails loud instead of fabricating one.
    const Dn2CppTypeInfo* const* requiredCustomModifiers;
    int32_t requiredCustomModifierCount;
    const Dn2CppTypeInfo* const* optionalCustomModifiers;
    int32_t optionalCustomModifierCount;
    int32_t customModifiersKnown;
    // The parameter type as a generic method's definition spells it, when that names
    // a method type parameter: an injective key naming each one by position, so two
    // definitions' types are equal exactly when their keys are. Null when it names
    // none, where paramType is the definition's type.
    const char* genericDefinitionKey;
    // How Invoke passes an argument the invoker thunk cannot take as a box of
    // paramType (DN2CPP_PASS_* bits), and the type they name: a by-ref parameter's
    // referent, a pointer's pointee, a function pointer's own type, or the
    // by-ref-like type. Zero otherwise.
    int32_t passKind;
    const Dn2CppTypeInfo* passType;
    // Null means no recorded default; a factory returning null records a null default.
    Dn2CppObject* (*defaultValue)();
    // Delegate-only pointee identity when Invoke's descriptor projects to Object.
    const Dn2CppTypeInfo* bindingPointeeType;
    // Query-only signature; Invoke keeps paramType, passKind and passType.
    const Dn2CppBindingSignature* reflectionSignature;
};

// The real CoreLib singleton, shared by Type.Missing and Missing.Value.
void dn2cpp_set_missing_value_factory(const Dn2CppTypeInfo* type, Dn2CppObject* (*factory)());

// Dn2CppParamInfo::passKind bits. The invoker thunk takes a by-ref or pointer
// argument as the raw pointer in its argument list and returns a by-ref result as
// the raw reference, so Invoke builds the one and dereferences the other.
#define DN2CPP_PASS_BYREF       0x1
#define DN2CPP_PASS_POINTER     0x2
#define DN2CPP_PASS_FNPTR       0x4
#define DN2CPP_PASS_BYREFLIKE   0x8
// A by-ref referent Invoke cannot copy: a value type without a type-info in the
// image, or a headerless handle.
#define DN2CPP_PASS_UNSUPPORTED 0x10
// A function-pointer leaf depends on a signature the metadata cannot identify.
// Invocation may pass its raw address; delegate binding must refuse the identity.
#define DN2CPP_PASS_SIGNATURE_UNKNOWN 0x20
// An unmanaged pointer whose terminal pointee is a function-pointer signature.
#define DN2CPP_PASS_FNPTR_POINTEE 0x40
// An unmanaged pointer's levels past the first (int** carries 1), in the byte at
// this shift; passType then names the innermost pointee, System.Void for void*.
// Levels past those a return row's depth bits count join a stand-in pointee, as
// they do on a return row, so both name one pointer type alike.
#define DN2CPP_PASS_POINTER_DEPTH_SHIFT 8

// A pointee type-info the image emits by name alone, where it has no type-info of
// its own: a function pointer type, spelled as .NET formats it, or a pointer's
// levels past those a return row's depth bits count. The emitter interns one per
// type, so a pointer to it has one identity.
constexpr Dn2CppTypeInfo dn2cpp_pointee_type_info(const char* name, bool valueType = false)
{
    return Dn2CppTypeInfo{ name, nullptr, nullptr, nullptr, nullptr,
        nullptr, nullptr, {}, nullptr, nullptr, {}, 0, 0,
        DN2CPP_TF_SEALED | (valueType ? DN2CPP_TF_VALUETYPE : 0), 0, 0, 0, {} };
}

// The MethodDef's formal parameter names and raw GenericParameterAttributes.
struct Dn2CppMethodGenericParameter
{
    const char* name;
    int32_t attrs;
    const Dn2CppBindingSignature* constraints;
    int32_t constraintCount;
};

struct Dn2CppGenericParameterCustomAttributes
{
    Dn2CppMetadataTable<Dn2CppAttrInfo> rows;
    int32_t count;
};

struct Dn2CppGenericTypeMetadata
{
    const Dn2CppMethodGenericParameter* parameters;
    int32_t parameterCount;
    const Dn2CppBindingSignature* base;
    const Dn2CppBindingSignature* interfaces;
    int32_t interfaceCount;
    bool parameterMetadataAvailable;
    bool publicDefaultConstructor;
    bool hasParameterCustomAttributes;
};

struct Dn2CppConstraintDeclaration
{
    const Dn2CppTypeInfo* type;
    const Dn2CppGenericTypeMetadata* metadata;
};
void dn2cpp_register_constraint_declarations(const Dn2CppConstraintDeclaration* declarations, int32_t count);

// Only a definition with retained attributes needs the table for its formal types.
struct Dn2CppAnnotatedGenericTypeMetadata : Dn2CppGenericTypeMetadata
{
    // A derived class is not an aggregate in C++11. Keep the generated
    // constraint table eligible for constant initialization.
    constexpr Dn2CppAnnotatedGenericTypeMetadata(
        const Dn2CppGenericTypeMetadata& definition, const Dn2CppGenericParameterCustomAttributes* attributes)
        : Dn2CppGenericTypeMetadata(definition), parameterCustomAttributes(attributes) {}
    const Dn2CppGenericParameterCustomAttributes* parameterCustomAttributes;
};

// Reflection method metadata. One entry per declared method in a type's
// Dn2CppTypeInfo::methods table. attrs uses the same STATIC/PUBLIC/PRIVATE bit
// layout as Dn2CppFieldInfo (DN2CPP_MTHA_* alias DN2CPP_FLDA_*). vtableSlot is the
// method's virtual slot (>= 0) or -1 for non-virtual, used by GetMethods to collapse
// an override onto its base virtual (a `new`/overload keeps both). fnPtr is the
// emitted method's function pointer (for Invoke), on a delegate's Invoke row the
// type's multicast invoker, or null when the method body was not reached/emitted.
struct Dn2CppMethodInfo
{
    const char* name;
    const Dn2CppTypeInfo* declaringType;
    const Dn2CppTypeInfo* returnType;
    Dn2CppMethodTableRef<Dn2CppParamInfo> parameters;
    int32_t paramCount;
    int32_t attrs;                       // DN2CPP_MTHA_* (== DN2CPP_FLDA_*) bits
    int32_t vtableSlot;                  // virtual slot, or -1
    void* fnPtr;
    // Signature-deduplicated invoker thunk: unboxes/casts the boxed args,
    // calls fnPtr with the right C++ signature, and boxes the result, except that a
    // by-ref or pointer argument arrives raw and a by-ref result returns raw
    // (DN2CPP_PASS_*), and a DN2CPP_MTHA_CONTEXTARG row's context arrives in `self`.
    // null when the method body was not reached/emitted (Invoke then throws), except
    // on a bodiless virtual row: Invoke hands its thunk the receiver's slot. Shape:
    //   Dn2CppObject* (*)(void* fn, Dn2CppObject* self, Dn2CppObject** args,
    //                     const Dn2CppTypeInfo* retType)
    void* invoker;
    // Custom attributes applied to this method/constructor; 0-fill trailing.
    Dn2CppMethodTableRef<Dn2CppAttrInfo> customAttrs;
    int32_t customAttrCount;
    // The method's sigShape ("(paramTypes):retType" in TypeDesc rendering, led by
    // "<typeArgs>" on a generic method's instantiation) — the overload
    // discriminator the hot-update loader matches an import against by string
    // equality when a type carries several same-(name, arity, static) methods
    // (chiefly the instantiations a generic method emits under one name).
    // Non-null only in a --hotupdate-base build; null otherwise (normal builds
    // never read it). Hand-written method rows that omit it (and the trailing
    // members below) value-initialize the rest to 0.
    const char* sigShape;
    // Raw ECMA MethodAttributes / MethodImplAttributes words (MethodBase.Attributes,
    // IsVirtual/IsAbstract/IsFinal, MethodImplementationFlags) + the method's
    // metadata token (MemberInfo.MetadataToken). 0-fill trailing convention.
    int32_t ilAttrs;
    int32_t ilImplAttrs;
    int32_t metadataToken;
    // The method's generic arity (0 for a non-generic method), including a
    // metadata-only definition without a compiled instantiation. Backs
    // GetMethod(name, genericParameterCount, …) arity matching. 0-fill trailing.
    int32_t genericParamCount;
    // The closed instantiation's type arguments (genericParamCount entries), or
    // null for a non-generic method or a metadata-only definition. Backs
    // MakeGenericMethod's in-image resolution
    // (rows sharing the definition's metadata token are matched argument-wise) and
    // MethodInfo.GetGenericArguments. 0-fill trailing convention.
    const Dn2CppTypeInfo* const* genericArgs;
    // Return-parameter custom modifiers; ordinary parameters carry the same
    // representation in Dn2CppParamInfo.
    const Dn2CppTypeInfo* const* returnRequiredCustomModifiers;
    int32_t returnRequiredCustomModifierCount;
    // Nonzero on a runtime template level's bodiless row whose body a clone could
    // run: a preserve rule on the definition's member admits it, so its refusal
    // names that rule. Every attrs bit already has a meaning; declared in this
    // padding slot so the row stays the size the allocation budgets fix.
    int32_t preservable;
    const Dn2CppTypeInfo* const* returnOptionalCustomModifiers;
    int32_t returnOptionalCustomModifierCount;
    int32_t returnCustomModifiersKnown;
    // The return type's Dn2CppParamInfo::genericDefinitionKey.
    const char* genericDefinitionReturnKey;
    // A closed class generic virtual override's slot, which closed signatures cannot
    // tell apart (M<U>(T) beside M<U>(object) at T = object): the new-slot definition
    // that introduces its override chain, as the base steps from declaringType to the
    // type declaring it and its metadata token. Zero on a new slot, whose slot is its
    // own, and on every other row.
    int32_t gvmRootDepth;
    int32_t gvmRootToken;
    // The referent of a by-ref return (DN2CPP_MTHA_RETURN_BYREF), else null.
    const Dn2CppTypeInfo* returnPassType;
    // Formal method parameters, shared by the definition and its compiled rows.
    const Dn2CppMethodGenericParameter* genericParameters;
    // Binding identity: a function-pointer leaf, Void for an unknown function
    // signature, or Object for an unresolved ordinary by-ref/pointer referent.
    // Invoke keeps the null returnPassType marker for IntPtr boxing.
    const Dn2CppTypeInfo* returnSignatureType;
    // Ordinary pointer identity; Invoke keeps returnPassType and its boxing ABI.
    const Dn2CppTypeInfo* returnBindingPointeeType;
    const Dn2CppBindingSignature* returnReflectionSignature;
    // Symbolic query context; never evidence for an invoker or delegate ABI.
    const Dn2CppMethodDefinitionSignature* definitionSignature;
    // The declaring type's initializer guard when entering this member triggers it
    // (a precise-init type's static method, constructor or value-type instance
    // method), else null. Invoker thunks are shared per signature, so the row
    // carries it.
    void (*initializer)();
    // ECMA parameter sequence zero belongs to the return, not the method itself.
    Dn2CppMethodTableRef<Dn2CppAttrInfo> returnCustomAttrs;
    int32_t returnCustomAttrCount;
    // Binding-only flags; the field's historic name refers to its constructor
    // use (VarArgs and final SZ-array ParamArray, including declaration-only rows).
    // A named method row can instead limit its visibility to typed lookup.
    int32_t constructorBinding;
};

constexpr int32_t DN2CPP_CTOR_PARAM_ARRAY = 1;
constexpr int32_t DN2CPP_CTOR_VARARGS = 2;
constexpr int32_t DN2CPP_MTHB_NAMED_TYPED_ONLY = 4;

// A synthesized constructor differs only in its allocation's declaring type.
struct Dn2CppMethodDelta
{
    // Address one is inaccessible and cannot be a native row's name string.
    uintptr_t storageKind = 1;
    Dn2CppMetadataHandle<Dn2CppMethodInfo> original;
    const Dn2CppTypeInfo* declaringType;
};
static_assert(sizeof(Dn2CppMethodDelta) == 3 * sizeof(void*), "unexpected native layout");

// Dn2CppMethodInfo::attrs bits; identical layout to DN2CPP_FLDA_* so the
// binding-flag matcher is shared between fields and methods.
#define DN2CPP_MTHA_STATIC      0x1
#define DN2CPP_MTHA_PUBLIC      0x2
#define DN2CPP_MTHA_PRIVATE     0x4
// Marks a non-bare 0-arg constructor (vararg or return custom modifiers). Shares bit 0x8
// with DN2CPP_MTHA_RETURN_POINTER_DEPTH_SHIFT because constructors return void.
#define DN2CPP_MTHA_NONBARE_CTOR 0x8
// MethodAttributes.SpecialName (operator methods, property/event accessors).
#define DN2CPP_MTHA_SPECIALNAME 0x20
// A generic method's closed instantiation (MethodBase.IsGenericMethod). ECMA
// MethodAttributes carries no genericness bit, so it rides the dn2cpp attrs word.
#define DN2CPP_MTHA_GENERIC     0x40
// A met…127108 tokens truncated…_culture_compare_slot(const Dn2CppNumberFormatInfo* culture);
const Dn2CppNumberFormatInfo* dn2cpp_culture_try_new_name(Dn2CppString* name, bool useUserOverride);
const Dn2CppNumberFormatInfo* dn2cpp_culture_new_lcid(int32_t lcid, bool useUserOverride);
const Dn2CppNumberFormatInfo* dn2cpp_culture_read_only(const Dn2CppNumberFormatInfo* culture);
const Dn2CppNumberFormatInfo* dn2cpp_nfi_read_only(const Dn2CppNumberFormatInfo* n);
int32_t dn2cpp_nfi_is_read_only(const Dn2CppNumberFormatInfo* n);
void dn2cpp_nfi_verify_writable(const Dn2CppNumberFormatInfo* n);
void dn2cpp_nfi_set_digits(Dn2CppNumberFormatInfo* n, int32_t value, bool currency);
void dn2cpp_nfi_set_currency_decimal(Dn2CppNumberFormatInfo* n, Dn2CppString* value);
void dn2cpp_nfi_set_currency_group(Dn2CppNumberFormatInfo* n, Dn2CppString* value);
// NumberFormatInfo.InvariantInfo: a DISTINCT singleton with the invariant
// field values but isNfi=1, so an InvariantInfo that escapes to `object`
// through an IFormatProvider-typed slot reports the NumberFormatInfo identity
// .NET reports (dn2cpp_nfi_invariant is the CultureInfo singleton). The two
// format identically; only the recovered managed identity differs.
const Dn2CppNumberFormatInfo* dn2cpp_nfi_invariant_info();
#ifndef DN2CPP_INVARIANT_GLOBALIZATION
extern int32_t (*dn2cpp_culture_lcid_from_name)(Dn2CppString*);
extern Dn2CppString* (*dn2cpp_culture_name_from_lcid)(int32_t);
#endif
#if defined(DN2CPP_INVARIANT_GLOBALIZATION) && !defined(DN2CPP_PREDEFINED_CULTURES_ONLY)
// Supplied by the generated image using the CoreLib name validator and normalizer.
extern Dn2CppString* (*dn2cpp_normalize_invariant_culture_name)(Dn2CppString*, bool*);
#endif
const Dn2CppNumberFormatInfo* dn2cpp_culture_by_name(Dn2CppString* name, bool cached = false, bool useUserOverride = true);
const Dn2CppNumberFormatInfo* dn2cpp_culture_create_specific(Dn2CppString* name);
Dn2CppNumberFormatInfo* dn2cpp_nfi_new();
// CurrentCulture and CurrentUICulture each resolve explicit process-wide
// override, nullable thread default, then the host locale. Their setters
// reject null; the thread-default setters clear on null.
const Dn2CppNumberFormatInfo* dn2cpp_culture_current();
void dn2cpp_culture_set_current(const Dn2CppNumberFormatInfo* c);
const Dn2CppNumberFormatInfo* dn2cpp_culture_current_ui();
const Dn2CppNumberFormatInfo* dn2cpp_culture_current_ui_override();
const Dn2CppNumberFormatInfo* dn2cpp_culture_user_default_ui();
Dn2CppObject** dn2cpp_culture_user_ui_slot();
const Dn2CppNumberFormatInfo* dn2cpp_culture_query_user_ui();
void dn2cpp_culture_set_current_ui(const Dn2CppNumberFormatInfo* c);
const Dn2CppNumberFormatInfo* dn2cpp_culture_default_thread();
void dn2cpp_culture_set_default_thread(const Dn2CppNumberFormatInfo* c);
const Dn2CppNumberFormatInfo* dn2cpp_culture_default_thread_ui();
void dn2cpp_culture_set_default_thread_ui(const Dn2CppNumberFormatInfo* c);
// InstalledUICulture always reports the host locale, not a managed override.
const Dn2CppNumberFormatInfo* dn2cpp_culture_installed_ui();
Dn2CppString* dn2cpp_culture_name(const Dn2CppNumberFormatInfo* c);
Dn2CppString* dn2cpp_culture_sort_name(const Dn2CppNumberFormatInfo* c);
void dn2cpp_compare_info_require_native_culture(const Dn2CppNumberFormatInfo* c);
Dn2CppString* dn2cpp_culture_two_letter_iso_language_name(const Dn2CppNumberFormatInfo* c);
Dn2CppString* dn2cpp_culture_tostring(const Dn2CppNumberFormatInfo* c);
bool dn2cpp_culture_is_predefined(Dn2CppString* name);
Dn2CppString* dn2cpp_culture_parent_name(const Dn2CppNumberFormatInfo* culture);
Dn2CppString* dn2cpp_culture_english_name(const Dn2CppNumberFormatInfo* culture);
Dn2CppObject** dn2cpp_culture_parent_slot(const Dn2CppNumberFormatInfo* culture);
Dn2CppObject** dn2cpp_culture_calendar_slot(const Dn2CppNumberFormatInfo* culture);
Dn2CppObject** dn2cpp_culture_date_format_slot(const Dn2CppNumberFormatInfo* culture);
Dn2CppObject* dn2cpp_culture_memberwise_clone(const Dn2CppNumberFormatInfo* culture);
void dn2cpp_set_culture_date_format_getter(Dn2CppObject* (*getter)(const Dn2CppNumberFormatInfo*));
bool dn2cpp_culture_use_user_override(const Dn2CppNumberFormatInfo* culture);
// TextInfo is a managed object, not an escaped numeric-format payload.
struct Dn2CppTextInfo : Dn2CppObject
{
    Dn2CppString* name;
    Dn2CppString* displayName;
    Dn2CppString* listSeparator;
    int32_t lcid;
    bool isReadOnly;
};
Dn2CppTextInfo* dn2cpp_culture_text_info(const Dn2CppNumberFormatInfo* culture);
Dn2CppTextInfo* dn2cpp_culture_cached_text(const Dn2CppNumberFormatInfo* culture);
void dn2cpp_culture_store_text(const Dn2CppNumberFormatInfo* culture, Dn2CppTextInfo* value);
Dn2CppObject* dn2cpp_textinfo_clone(Dn2CppTextInfo* info);
Dn2CppTextInfo* dn2cpp_textinfo_read_only(Dn2CppTextInfo* info);
Dn2CppString* dn2cpp_textinfo_list_separator(Dn2CppTextInfo* info);
void dn2cpp_textinfo_set_list_separator(Dn2CppTextInfo* info, Dn2CppString* value);
void dn2cpp_textinfo_require_invariant(Dn2CppTextInfo* info);
// CultureInfo.LCID (see Dn2CppNumberFormatInfo::lcid for the three answers), and
// the reverse lookup CultureInfo.GetCultureInfo(int) needs. The reverse lookup
// returns NULL for an LCID no modeled culture carries — including 4096 itself,
// which real .NET also refuses (it names the ABSENCE of an LCID, so it can never
// identify a culture) — and the caller raises the ArgumentException family
// CultureNotFoundException belongs to.
int32_t dn2cpp_culture_lcid(const Dn2CppNumberFormatInfo* c);
const Dn2CppNumberFormatInfo* dn2cpp_culture_by_lcid(int32_t lcid);
int32_t dn2cpp_culture_is_neutral(const Dn2CppNumberFormatInfo* c);
void dn2cpp_nfi_set_number_decimal(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_number_group(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_negative_sign(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_positive_sign(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_nan(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_pos_inf(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_neg_inf(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_percent_symbol(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
void dn2cpp_nfi_set_currency_symbol(Dn2CppNumberFormatInfo* n, Dn2CppString* v);
// NumberGroupSizes / CurrencyGroupSizes / PercentGroupSizes. The getter builds a
// fresh int[] per call, as real .NET's does (two reads are not reference-equal, and
// mutating the returned array does not move the culture's formatting). The setter
// validates against the selected axis and traps on changes to modeled grouping.
// `which` names the property in the message.
// `ti` is the Int32[] handle the emit arms supply — see dn2cpp_decimal_get_bits for
// why the shared int-array handle is not enough. Null degrades to it.
Dn2CppArrayI4* dn2cpp_nfi_group_sizes(const Dn2CppNumberFormatInfo* n, const Dn2CppTypeInfo* ti, int32_t axis = 0);
void dn2cpp_nfi_set_group_sizes(const Dn2CppNumberFormatInfo* n, Dn2CppArrayI4* v, const char* which);
// Shared culture helpers used by every numeric formatter: resolve a possibly-null
// NFI to the CURRENT culture (.NET's null-provider rule — see the contract at the
// definition), and re-render a known-ASCII numeric buffer with the culture's
// (multi-char) decimal/sign/exponent symbols. Exposed so per-namespace intrinsic
// units (e.g. Decimal) localize identically to the core formatters.
const Dn2CppNumberFormatInfo* dn2cpp_nfi_or_current(const Dn2CppNumberFormatInfo* n);
// Set for good once any culture or NumberFormatInfo has a symbol that starts with a digit.
extern std::atomic<bool> dn2cpp_nfi_digit_symbol;
Dn2CppString* dn2cpp_localize_ascii(const char* buf, int len, const Dn2CppNumberFormatInfo* n);
// Culture-bearing formatter variants. The no-suffix forms above pass a null NFI,
// i.e. they format in the CURRENT culture — which is what the provider-less .NET
// overloads they serve do. Pass dn2cpp_nfi_invariant() to mean invariant.
Dn2CppString* dn2cpp_double_to_string_c(double v, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_float_to_string_c(float v, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_double_to_string_lower_c(double v, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_float_to_string_lower_c(float v, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_format_int_c(int64_t v, int32_t byteWidth, Dn2CppString* fmt, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_format_uint_c(uint64_t v, int32_t byteWidth, Dn2CppString* fmt, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_format_r8_c(double v, Dn2CppString* fmt, const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_format_r4_c(float v, Dn2CppString* fmt, const Dn2CppNumberFormatInfo* n);
// The most digits a floating-point precision prints; the formatters' buffers are sized by it.
#define DN2CPP_MAX_REAL_PRECISION 999
// "G" with a precision of 1 to DN2CPP_MAX_REAL_PRECISION.
Dn2CppString* dn2cpp_double_to_string_precision_c(double v, int precision, bool lowerExponent,
                                                  const Dn2CppNumberFormatInfo* n);
// A custom format of digits[0..count) x 10^-scale (count <= 29); nullptr when
// `fmt` is standard. Decimal formats its exact digits, never a double's.
Dn2CppString* dn2cpp_format_decimal_custom_c(const char* digits, int32_t count, int32_t scale,
                                             int32_t negative, Dn2CppString* fmt,
                                             const Dn2CppNumberFormatInfo* n);
Dn2CppString* dn2cpp_format_decimal_standard_c(const char* digits, int32_t count, int32_t scale,
                                               int32_t negative, Dn2CppString* fmt,
                                               const Dn2CppNumberFormatInfo* n);
int32_t dn2cpp_integral_format_uses_provider(Dn2CppString* fmt, int32_t negative);
Dn2CppString* dn2cpp_format_boxed_datetime(Dn2CppObject* box, Dn2CppString* fmt, int32_t kind,
                                            Dn2CppObject* provider = nullptr);

inline Dn2CppString* dn2cpp_try_format_boxed_datetime(Dn2CppObject* box, Dn2CppString* fmt,
                                                       Dn2CppObject* provider = nullptr)
{
    const int32_t kind = box != nullptr && box->type != nullptr ? box->type->varianceOrDateFormat : 0;
    return kind != 0 ? dn2cpp_format_boxed_datetime(box, fmt, kind, provider) : nullptr;
}

// Registered only for images with formatted interface calls. The signatures
// are the corresponding CoreLib System.Number entry points.
struct Dn2CppIntegerFormats
{
    Dn2CppString* (*FormatInt32)(int32_t, int32_t, Dn2CppString*, Dn2CppObject*);
    Dn2CppString* (*FormatUInt32)(uint32_t, Dn2CppString*, Dn2CppObject*);
    Dn2CppString* (*FormatInt64)(int64_t, Dn2CppString*, Dn2CppObject*);
    Dn2CppString* (*FormatUInt64)(uint64_t, Dn2CppString*, Dn2CppObject*);
};
extern Dn2CppIntegerFormats dn2cpp_integer_formats;
using Dn2CppFormatR4 = Dn2CppString* (*)(float, Dn2CppString*, const Dn2CppNumberFormatInfo*);
using Dn2CppFormatR8 = Dn2CppString* (*)(double, Dn2CppString*, const Dn2CppNumberFormatInfo*);
extern Dn2CppFormatR4 dn2cpp_number_format_r4;
extern Dn2CppFormatR8 dn2cpp_number_format_r8;

// Returns nullptr for a nonnumeric box; numeric default and explicit formats
// use the same provider consumption rules as direct numeric calls.
Dn2CppString* dn2cpp_format_boxed_numeric(Dn2CppObject* box, Dn2CppString* fmt,
    Dn2CppObject* provider);

// --- System.Decimal ---
// A value type modeled as an intrinsic (the real corelib Decimal.ToString reaches
// Number.FormatDecimal -> ArrayPool -> EventSource -> Calli, which we cannot
// transpile). value = (-1)^sign * mantissa * 10^-scale, the mantissa a 96-bit integer
// in _hi32:_lo64. `scale` is 0..28 and trailing zeros are significant, so 1.50m keeps
// mantissa 150 / scale 2 and prints "1.50". Passed by value.
//
// The fields are .NET's, in .NET's order, with sign and scale packed into _flags the
// way .NET packs them, because a serializer that treats an unmanaged value as a blob
// memcpys the whole thing: these sixteen bytes ARE the wire image, and GetBits' flags
// word is _flags verbatim.
struct DN2CPP_MANAGED_WIDE_ALIGN Dn2CppDecimal
{
    int32_t  _flags;  // scale in bits 16..23, sign in bit 31; every other bit zero
    uint32_t _hi32;   // high 32 bits of the 96-bit mantissa
    uint64_t _lo64;   // low 64 bits of the 96-bit mantissa

    constexpr int32_t scale() const { return (int32_t)(((uint32_t)_flags >> 16) & 0xFFu); }
    constexpr int32_t sign() const { return (int32_t)((uint32_t)_flags >> 31); }
};
// The flags assembly, shared by the runtime's two writers and by the assertions below.
// The shift is unsigned and cast back: `1 << 31` on a signed int32 is undefined
// behaviour under C++17, the tree's standard.
constexpr int32_t dn2cpp_dec_flags(int32_t scale, int32_t sign)
{
    return (int32_t)(((uint32_t)(scale & 0xFF) << 16) | ((uint32_t)(sign & 1) << 31));
}
// The layout, pinned where the compiler can check it: a host that laid the fields out
// any other way would put different bytes on the wire, which is a silently wrong answer
// rather than a failure — so make it fail to COMPILE instead. The bit positions are
// asserted through the accessors, so the packing and its inverse cannot drift apart.
static_assert(sizeof(Dn2CppDecimal) == 16, "decimal must be .NET's sixteen bytes");
static_assert(alignof(Dn2CppDecimal) == 8, "decimal must be eight-byte aligned");
static_assert(offsetof(Dn2CppDecimal, _flags) == 0 && offsetof(Dn2CppDecimal, _hi32) == 4
    && offsetof(Dn2CppDecimal, _lo64) == 8, "the field order is .NET's");
static_assert(dn2cpp_dec_flags(0, 0) == 0, "zero scale and a positive sign is the zero word");
static_assert(dn2cpp_dec_flags(2, 0) == 0x00020000, "the scale byte sits at bits 16..23");
static_assert((uint32_t)dn2cpp_dec_flags(3, 1) == 0x80030000u, "the sign is bit 31");
static_assert(Dn2CppDecimal{ dn2cpp_dec_flags(28, 1), 0, 1 }.scale() == 28
    && Dn2CppDecimal{ dn2cpp_dec_flags(28, 1), 0, 1 }.sign() == 1,
    "the accessors invert the packing");

// Divides the coefficient in caller storage without changing the flags.
uint32_t dn2cpp_decimal_divmod1e9(Dn2CppDecimal* value);

// Constructors. `from_parts` is the .NET `Decimal(int lo, int mid, int hi, bool
// isNegative, byte scale)` ctor (and the bit-pattern form); the rest are the
// numeric implicit/explicit conversions into decimal.
Dn2CppDecimal dn2cpp_decimal_from_parts(int32_t lo, int32_t mid, int32_t hi, int32_t isNeg, int32_t scale);
Dn2CppDecimal dn2cpp_decimal_from_bits(const int32_t* bits, int32_t length);
Dn2CppDecimal dn2cpp_decimal_from_bits_array(Dn2CppArrayI4* bits);
Dn2CppDecimal dn2cpp_decimal_from_i4(int32_t v);
Dn2CppDecimal dn2cpp_decimal_from_u4(uint32_t v);
// Decimal.GetBits: the .NET int[4] layout { lo32, mid32, hi32, flags } — lo32|(mid32<<32)
// is the low 64 mantissa bits, hi32 the high 32, flags packs scale in bits 16..23 and the
// sign in bit 31. The array form allocates a fresh int32[4]; the span form writes into a
// caller Span<int> (>= 4 required — a shorter one raises a catchable ArgumentException)
// and returns 4 (the element count written).
Dn2CppArrayI4* dn2cpp_decimal_get_bits(Dn2CppDecimal a, const Dn2CppTypeInfo* ti);
int32_t dn2cpp_decimal_get_bits_span(Dn2CppDecimal a, int32_t* dst, int32_t destLen);
int32_t dn2cpp_decimal_try_get_bits(Dn2CppDecimal a, int32_t* dst, int32_t destLen, int32_t* written);
Dn2CppDecimal dn2cpp_decimal_from_i8(int64_t v);
Dn2CppDecimal dn2cpp_decimal_from_u8(uint64_t v);
Dn2CppDecimal dn2cpp_decimal_from_double(double v);
Dn2CppDecimal dn2cpp_decimal_from_float(float v);

// Arithmetic. Every operator rounds half to even to fit the 96-bit mantissa /
// 28-digit scale, and an inexact quotient drops its trailing zeros.
Dn2CppDecimal dn2cpp_decimal_add(Dn2CppDecimal a, Dn2CppDecimal b);
Dn2CppDecimal dn2cpp_decimal_sub(Dn2CppDecimal a, Dn2CppDecimal b);
Dn2CppDecimal dn2cpp_decimal_mul(Dn2CppDecimal a, Dn2CppDecimal b);
Dn2CppDecimal dn2cpp_decimal_div(Dn2CppDecimal a, Dn2CppDecimal b);
Dn2CppDecimal dn2cpp_decimal_rem(Dn2CppDecimal a, Dn2CppDecimal b);
Dn2CppDecimal dn2cpp_decimal_neg(Dn2CppDecimal a);

// Three-way compare: -1 if a<b, 0 if equal, 1 if a>b (scale-independent).
int32_t dn2cpp_decimal_cmp(Dn2CppDecimal a, Dn2CppDecimal b);

// INumberBase<decimal> predicates and magnitude selectors, matching the BCL
// Decimal bodies: IsCanonical is representation-sensitive (scale 0, or a
// mantissa with no trailing decimal zero); Is{Even,Odd}Integer require an
// integer value and test the truncated 96-bit mantissa's low bit (a
// non-integer is neither); Max/MinMagnitude compare |x| vs |y| and break
// magnitude ties toward the non-negative / negative x respectively (the
// *MagnitudeNumber variants are identical — decimal has no NaN).
int32_t dn2cpp_decimal_is_canonical(Dn2CppDecimal a);
int32_t dn2cpp_decimal_is_even_integer(Dn2CppDecimal a);
int32_t dn2cpp_decimal_is_odd_integer(Dn2CppDecimal a);
Dn2CppDecimal dn2cpp_decimal_max_magnitude(Dn2CppDecimal x, Dn2CppDecimal y);
Dn2CppDecimal dn2cpp_decimal_min_magnitude(Dn2CppDecimal x, Dn2CppDecimal y);

// Floating-point conversions.
double  dn2cpp_decimal_to_double(Dn2CppDecimal a);
float   dn2cpp_decimal_to_float(Dn2CppDecimal a);
uint16_t dn2cpp_decimal_to_half_bits(Dn2CppDecimal a);
uint16_t dn2cpp_decimal_to_bfloat16_bits(Dn2CppDecimal a);
// Raw integer extraction for Convert and generic-math TryConvert.
int64_t dn2cpp_decimal_to_i8(Dn2CppDecimal a);
uint64_t dn2cpp_decimal_to_u8(Dn2CppDecimal a);

// OLE currency stores ten-thousandths in a signed 64-bit integer.
int64_t dn2cpp_decimal_to_oa_currency(Dn2CppDecimal a);
Dn2CppDecimal dn2cpp_decimal_from_oa_currency(int64_t value);

// Rounding statics. `digits` is the kept decimal places (Round); `mode` is the
// MidpointRounding enum value (0 = ToEven/banker's, 1 = AwayFromZero,
// 2 = ToZero, 3 = ToNegativeInfinity, 4 = ToPositiveInfinity) — an invalid
// mode raises a catchable ArgumentException like the BCL, even when no digit
// would be dropped.
Dn2CppDecimal dn2cpp_decimal_round(Dn2CppDecimal a, int32_t digits, int32_t mode);
Dn2CppDecimal dn2cpp_decimal_truncate(Dn2CppDecimal a);
Dn2CppDecimal dn2cpp_decimal_floor(Dn2CppDecimal a);
Dn2CppDecimal dn2cpp_decimal_ceiling(Dn2CppDecimal a);
Dn2CppDecimal dn2cpp_decimal_abs(Dn2CppDecimal a);

// Decimal.ToX and explicit casts check the full magnitude after truncation.
// A negative fraction that truncates to zero fits even an unsigned destination.
template <typename T>
inline T dn2cpp_decimal_to_integer(Dn2CppDecimal a)
{
    using Limits = std::numeric_limits<T>;
    constexpr uint64_t positiveLimit = Limits::max();
    constexpr uint64_t negativeLimit = Limits::is_signed ? positiveLimit + 1 : 0;
    a = dn2cpp_decimal_truncate(a);
    if (a._hi32 != 0 || a._lo64 > (a.sign() ? negativeLimit : positiveLimit))
    {
        if (std::is_same<T, char16_t>::value)
            dn2cpp_throw_sr0(&dn2cpp_overflow_exception_type, DN2CPP_SR_OVERFLOW_CHAR);
        else
            dn2cpp_integer_overflow(sizeof(T) * 8, Limits::is_signed);
    }
    if (Limits::is_signed)
    {
        if (a.sign())
            return a._lo64 == negativeLimit ? Limits::min() : static_cast<T>(-static_cast<int64_t>(a._lo64));
    }
    return static_cast<T>(a._lo64);
}

// ToString: default ("G", preserves scale) and the standard-format-string form
// (F/N/C/P/E/G/D-less number specifiers via the shared number path); culture
// variant takes the NumberFormatInfo (decimal/group separators, sign symbols).
Dn2CppString* dn2cpp_decimal_to_string(Dn2CppDecimal a);
Dn2CppString* dn2cpp_decimal_format(Dn2CppDecimal a, Dn2CppString* fmt);
Dn2CppString* dn2cpp_decimal_format_c(Dn2CppDecimal a, Dn2CppString* fmt, const Dn2CppNumberFormatInfo* n);
// Parse (invariant): optional whitespace, optional sign, digits with one optional
// decimal point and optional group separators. TryParse writes *out and returns
// 1/0; Parse traps on malformed input.
int32_t dn2cpp_decimal_try_parse(Dn2CppString* s, Dn2CppDecimal* out);
Dn2CppDecimal dn2cpp_decimal_parse(Dn2CppString* s);
// NumberStyles-honoring parse (the dn2cpp_parse.cpp state machine + a .NET
// NumberToDecimal-style conversion: scale preserved, fraction digits beyond
// 28 rounded half-even). Parse forms throw Format/Overflow/Argument[Null];
// TryParse forms return 0/1 but still throw ArgumentException on an invalid
// styles combination. A null provider means the invariant culture.
int32_t dn2cpp_decimal_tryparse_styles_chars(const char16_t* p, int32_t n, int32_t styles,
                                             const Dn2CppNumberFormatInfo* nfi, Dn2CppDecimal* out);
int32_t dn2cpp_decimal_tryparse_styles_utf8(const char* p, int32_t n, int32_t styles,
                                          const Dn2CppNumberFormatInfo* nfi, Dn2CppDecimal* out);
int32_t dn2cpp_decimal_tryparse_styles_str(Dn2CppString* s, int32_t styles,
                                           const Dn2CppNumberFormatInfo* nfi, Dn2CppDecimal* out);
Dn2CppDecimal dn2cpp_decimal_parse_styles_chars(const char16_t* p, int32_t n, int32_t styles,
                                                const Dn2CppNumberFormatInfo* nfi);
Dn2CppDecimal dn2cpp_decimal_parse_styles_utf8(const char* p, int32_t n, int32_t styles,
                                             const Dn2CppNumberFormatInfo* nfi);
Dn2CppDecimal dn2cpp_decimal_parse_styles_str(Dn2CppString* s, int32_t styles,
                                              const Dn2CppNumberFormatInfo* nfi);
// Scale-insensitive hash for a boxed decimal: equal values (1.0m == 1.00m) hash
// equal — canonicalizes by stripping trailing zero digits before mixing the
// mantissa/sign (the exact value need not match .NET's, only the contract). Used
// by dn2cpp_object_gethashcode for a boxed System.Decimal.
int32_t dn2cpp_decimal_hash(Dn2CppDecimal a);
// Convert.ToDecimal(string/object): null -> 0m, a string parses NumberStyles.Number,
// a boxed source reads through the IConvertible matrix.
Dn2CppDecimal dn2cpp_convert_str_to_decimal(Dn2CppString* s);
Dn2CppDecimal dn2cpp_convert_obj_to_decimal(Dn2CppObject* v);

// --- System.TimeSpan / System.DateTime ---
// Two intrinsic value types (like Dn2CppDecimal): the real corelib DateTime /
// TimeSpan reach Number formatting / InternalCall / culture, which we cannot
// transpile, so they are modeled here with C++ helpers (InvariantCulture only).
// A tick is 100ns. TimeSpan is a signed 64-bit tick count. DateTime is a tick
// count since 0001-01-01 00:00:00 (always 0..3155378975999999999) plus a
// DateTimeKind (0=Unspecified, 1=Utc, 2=Local). Both passed by value.
struct DN2CPP_MANAGED_WIDE_ALIGN Dn2CppTimeSpan { int64_t ticks; };

// DateTime is ONE int64 word, laid out exactly as .NET's `DateTime._dateData`: the
// tick count in the low 62 bits and the DateTimeKind in the top two. That is what
// makes `sizeof(DateTime)` 8, which every size reader answers with — the emit-time
// `Unsafe.SizeOf<T>()` / IL `sizeof` lowerings, the reflected `dn2cpp_layout_size`,
// the box payload, the array element stride, the `Unsafe.Add`/`ByteOffset`
// arithmetic. `Nullable<DateTime>` follows for free at 16.
//
// A SINGLE SCALAR with shift/mask accessors, deliberately NOT a bit-field: a
// bit-field's allocation unit is implementation-defined (MSVC lays a 62-bit signed
// field beside its 2-bit neighbour differently from clang), which would make the byte
// image host-compiler-dependent in a type that crosses the hot-update ABI boundary and
// is serialized by the Godot lane.
//
// DateTime.MaxValue.Ticks is 3155378975999999999 < 2^62, so every legal value is
// representable — but an ILLEGAL one is not, and would smear into the kind bits. That
// is why dn2cpp_datetime_pack VALIDATES rather than masking, throwing the
// ArgumentOutOfRangeException real .NET throws.
struct DN2CPP_MANAGED_WIDE_ALIGN Dn2CppDateTime
{
    int64_t _dateData;

    // The tick count (0 .. 3155378975999999999).
    constexpr int64_t ticks() const { return (int64_t)((uint64_t)_dateData & 0x3FFFFFFFFFFFFFFFULL); }
    // The DateTimeKind (0=Unspecified, 1=Utc, 2=Local). The raw flag value 3 is
    // .NET's KindLocalAmbiguousDst, which its public `Kind` property reports as
    // Local. Binary deserialization and UTC-to-local conversion preserve it so
    // time-zone queries can distinguish the two instants in a repeated hour.
    constexpr int32_t kind() const
    {
        return static_cast<int32_t>(static_cast<uint64_t>(_dateData) >> 62) == 3
            ? 2 : static_cast<int32_t>(static_cast<uint64_t>(_dateData) >> 62);
    }
};
// Ticks past DateTime.MaxValue, kept next to the struct that bounds on it.
#define DN2CPP_DT_MAX_TICKS 3155378975999999999LL
// The word assembly, shared by the two constructors below. The shift is done in
// UNSIGNED arithmetic and cast back: kind 2 sets bit 63, and `2LL << 62` on a signed
// int64 is undefined behaviour under C++17 (the tree's standard), whereas the
// unsigned shift and the implementation-defined-but-two's-complement narrowing back
// are what every target dn2cpp emits for actually does.
constexpr Dn2CppDateTime dn2cpp_dt_word(int64_t ticks, int32_t kind)
{
    return Dn2CppDateTime{ (int64_t)((uint64_t)ticks | ((uint64_t)(uint32_t)(kind & 3) << 62)) };
}
// The layout, pinned where the compiler can check it. This is the WINDOWS argument
// made testable: nothing here can be laid out two ways — the struct has one member,
// and the accessors are `&`/`>>` on a uint64_t rather than a bit-field, whose
// ALLOCATION UNIT is implementation-defined (MSVC starts a new unit when the declared
// type changes, so `int64_t:62` beside an `int32_t:2` is 16 bytes there and 8 under
// clang, and even same-type fields differ in which end the first one occupies). So a
// host whose layout disagreed would fail to COMPILE, in a type that crosses the
// hot-update ABI boundary and whose bit image DateTimeLayoutSubset diffs against real
// .NET's. The magic words are .NET's own: MinValue, MaxValue, and 2024-03-05T06:07:08
// at each kind, read off CoreCLR through Unsafe.As.
static_assert(sizeof(Dn2CppDateTime) == 8, "DateTime must be .NET's eight bytes");
static_assert(alignof(Dn2CppDateTime) == 8, "DateTime must be eight-byte aligned");
static_assert(dn2cpp_dt_word(0, 0)._dateData == 0, "MinValue is the zero word");
static_assert((uint64_t)dn2cpp_dt_word(DN2CPP_DT_MAX_TICKS, 0)._dateData == 0x2BCA2875F4373FFFULL,
    "MaxValue is the tick count with no kind bits");
static_assert((uint64_t)dn2cpp_dt_word(638452156280000000LL, 0)._dateData == 0x08DC3CDA7D26CE00ULL,
    "Unspecified leaves the top two bits clear");
static_assert((uint64_t)dn2cpp_dt_word(638452156280000000LL, 1)._dateData == 0x48DC3CDA7D26CE00ULL,
    "Utc is 0b01 in the top two bits");
static_assert((uint64_t)dn2cpp_dt_word(638452156280000000LL, 2)._dateData == 0x88DC3CDA7D26CE00ULL,
    "Local is 0b10 in the top two bits");
static_assert(dn2cpp_dt_word(638452156280000000LL, 2).ticks() == 638452156280000000LL
    && dn2cpp_dt_word(638452156280000000LL, 2).kind() == 2, "the accessors invert the packing");
static_assert(Dn2CppDateTime{ (int64_t)0xC000000000000000ULL }.kind() == 2,
    "the KindLocalAmbiguousDst flag pair reads as Local, as .NET's Kind property does");
// The checked constructor: every .NET-visible DateTime goes through here, so no
// unrepresentable value can exist. Out of range throws ArgumentOutOfRangeException,
// matching `new DateTime(long)`, `AddTicks`, `Add*` and the +/- operators.
inline Dn2CppDateTime dn2cpp_datetime_pack(int64_t ticks, int32_t kind)
{
    if (ticks < 0 || ticks > DN2CPP_DT_MAX_TICKS)
        dn2cpp_throw_argument_out_of_range();
    return dn2cpp_dt_word(ticks, kind);
}
// Use only for time-zone conversions whose managed contract clamps the clock
// at MinValue/MaxValue rather than throwing.
inline Dn2CppDateTime dn2cpp_datetime_pack_clamped(int64_t ticks, int32_t kind)
{
    if (ticks < 0) ticks = 0;
    else if (ticks > DN2CPP_DT_MAX_TICKS) ticks = DN2CPP_DT_MAX_TICKS;
    return dn2cpp_dt_word(ticks, kind);
}
// System.DateTimeOffset. Mirrors the real BCL layout: a "clock" tick count
// (the wall-clock value as observed at this offset, = the DateTime property's ticks)
// plus the offset from UTC in whole minutes. UtcTicks = ticks - offsetMinutes*TPM.
struct DN2CPP_MANAGED_WIDE_ALIGN Dn2CppDateTimeOffset
{
    Dn2CppDateTimeOffset() = default;
    constexpr Dn2CppDateTimeOffset(int64_t clock, int32_t minutes) : ticks(clock), offsetMinutes(minutes) {}
    int64_t ticks;
    int32_t offsetMinutes;
    // Task's raw default-result comparison observes the whole managed extent.
    uint8_t storageTail[4]{};
};
// System.DateOnly: a date with no time, stored as a day number (days since
// 0001-01-01; DayNumber 0..3652058). System.TimeOnly: a time within a day, stored as
// a tick count since midnight (0..863999999999). Both passed by value, InvariantCulture
// only — modeled like DateTime/TimeSpan because the real corelib types reach the same
// Number formatting / calendar / culture paths.
struct Dn2CppDateOnly { int32_t dayNumber; };
struct DN2CPP_MANAGED_WIDE_ALIGN Dn2CppTimeOnly { int64_t ticks; };

// System.Runtime.InteropServices.GCHandle. dn2cpp's managed heap is NON-MOVING (Boehm
// is conservative mark-and-sweep; the fallback allocator is calloc), so an object's
// address is stable for its lifetime and GC pinning is *identity* — nothing to pin and
// nothing to release. GCHandle is in s_intrinsicTypes, so the BCL members' real bodies
// are cut and each is lowered at the call site.
//
// Cell model — the equivalent of real .NET's handle-table slot. Every allocated handle
// owns one shared Dn2CppGCHandleCell (runtime-private) and the struct is a single
// pointer to it, exactly one IntPtr wide like the real GCHandle. A Normal/Pinned cell
// is GC_MALLOC_UNCOLLECTABLE — scanned but never collected — so the cell itself roots
// the target: a handle whose only surviving representation is its ToIntPtr value parked
// outside GC-visible memory still keeps its target alive, as the real handle table
// does. Pinned additionally caches the data address captured at Alloc time.
// Weak/WeakTrackResurrection cells delegate to the low-level IntPtr-handle table below
// and carry no strong `target`, so a weak handle really is weak. Cell kind =
// GCHandleType + 1 (0 = freed).
//
// Free clears the SHARED cell, so it propagates to every copy of the struct and through
// ToIntPtr/FromIntPtr round trips, like real .NET invalidating the table slot. Mirroring
// real .NET: the receiver Free was called on is zeroed, so on THAT copy IsAllocated goes
// false and Target/Free throw InvalidOperationException; a STALE copy still reads
// IsAllocated true, its Target is null without throwing, and its Free is a no-op.
// ToIntPtr returns the stable cell address and never throws (0 for a zeroed handle);
// FromIntPtr(0) throws. AddrOfPinnedObject on a live non-Pinned handle throws. The
// Target setter writes the shared cell and on a Pinned handle re-pins.
//
// A freed cell is NEVER GC_FREE'd: a stale struct copy may still point at it, and
// GC_FREE would let the block be reallocated as an unrelated object, turning that stale
// read into type confusion. It is cleared (kind -> 0, detectable from any copy without
// touching freed memory) and recycled through a private free pool. Consequences, all
// shared with the real handle table: a stale copy can observe a recycled slot as some
// LATER handle's live cell; pooled cells never return to the OS; and Target/Free races
// on one handle are out of scope (single-threaded handle use only).
struct Dn2CppGCHandleCell;
struct Dn2CppGCHandle
{
    Dn2CppGCHandleCell* cell; // shared slot; null = default(GCHandle) / this copy Free'd
};
// handleType is the raw GCHandleType (0=Weak,1=WeakTrackResurrection,2=Normal,3=Pinned).
Dn2CppGCHandle dn2cpp_gchandle_alloc(Dn2CppObject* target, void* dataAddr, int32_t handleType);
Dn2CppObject* dn2cpp_gchandle_target(Dn2CppGCHandle h);   // null cell -> InvalidOperationException; freed cell -> null
void dn2cpp_gchandle_set_target(Dn2CppGCHandle h, Dn2CppObject* value); // writes the cell: reaches all copies
void* dn2cpp_gchandle_addr(Dn2CppGCHandle h);             // non-Pinned -> InvalidOperationException
int32_t dn2cpp_gchandle_is_allocated(Dn2CppGCHandle h);   // cell != null (never throws)
void dn2cpp_gchandle_free(Dn2CppGCHandle* h);             // clears the cell + zeroes *h
void dn2cpp_gchandle_free_value(Dn2CppGCHandle h);        // rvalue receiver: clears the cell only
intptr_t dn2cpp_gchandle_export(Dn2CppGCHandle h);        // explicit conversion for a native consumer
intptr_t dn2cpp_gchandle_to_intptr(Dn2CppGCHandle h);     // the cell address (stable); 0 for a zeroed handle
Dn2CppGCHandle dn2cpp_gchandle_from_intptr(intptr_t v);   // 0 -> InvalidOperationException

// CoreLib creates, owns and frees the wrapper. The adapter in the generated
// image supplies the actual field offsets, the two IID lookups and the optional
// managed QueryInterface hook. No copy of the private managed layout is used.
struct Dn2CppCcwContract
{
    intptr_t (*handle)(void*);
    uint64_t* (*count)(void*);
    void (*setObject)(Dn2CppObject*, Dn2CppObject*);
    intptr_t (*runtimeInterface)(void*, const void*);
    intptr_t (*userInterface)(void*, const void*);
    int32_t (*customInterface)(Dn2CppObject*, const void*, intptr_t*);
};

void dn2cpp_ccw_iunknown(void* query, void* addRef, void* release);
intptr_t dn2cpp_ccw_tagged_version();
void* dn2cpp_ccw_untracked_ref();
void dn2cpp_ccw_register(const Dn2CppCcwContract* contract);
intptr_t dn2cpp_ccw_allocate_handle(Dn2CppObject* key, void* releaserSlot);
uint32_t dn2cpp_ccw_acquire(void* wrapper, Dn2CppObject* holder, Dn2CppObject* instance);

// Raw handle tokens used by WeakReference, WeakGCHandle<T> and PinnedGCHandle<T>.
// Weak slots use Boehm short/long disappearing links. A token names an uncollectable
// slot until InternalFree, so it can be kept as a plain integer.
intptr_t dn2cpp_gchandle_internal_alloc(Dn2CppObject* target, int32_t handleType);
// The weak slot of a holder that never frees it, such as WeakReference. It is
// collectible: its holder is scanned and records the token's store like a reference's.
intptr_t dn2cpp_weakslot_alloc(Dn2CppObject* target, int32_t handleType);
Dn2CppObject* dn2cpp_gchandle_internal_get(intptr_t handle);
void dn2cpp_gchandle_internal_set(intptr_t handle, Dn2CppObject* target);
void dn2cpp_gchandle_internal_free(intptr_t handle);
Dn2CppObject* dn2cpp_gchandle_internal_compare_exchange(intptr_t handle, Dn2CppObject* value, Dn2CppObject* oldValue);

// System.Runtime.CompilerServices.DependentHandle — the ephemeron primitive
// behind ConditionalWeakTable (real .NET: a handle-table InternalCall surface).
// A cell pairs a weak target with a strong dependent:
//   - target: a low-level weak handle (dn2cpp_gchandle_internal_*, short link) —
//     reads yield null once the target was collected or set to null;
//   - dependent: an ordinary scanned pointer in the cell, so it stays strongly
//     reachable for the cell's lifetime. Reads hand it out only while the
//     target is still alive, matching the ephemeron read contract.
// Approximation bound (vs a real ephemeron): the dependent's liveness is not
// CONDITIONED on the target's — a dependent that itself references its target
// keeps the pair alive (a leak real .NET avoids). A ConditionalWeakTable whose
// values are null or independent of their keys — ArrayPool<T>.Shared's
// TLS-bucket registry, the only framework driver in the tree — is exact.
// The cell is ordinary GC memory: the Dn2CppDependentHandle value embedded in
// CWT's Entry structs (scanned) is what keeps it alive; free retires the weak
// handle and drops the dependent, and the empty cell itself is reclaimed by
// the collector once no handle copy survives.
struct Dn2CppDependentCell { intptr_t targetWeak; Dn2CppObject* dependent; };
struct Dn2CppDependentHandle
{
    Dn2CppDependentCell* cell; // null = default(DependentHandle) / Dispose'd
};
Dn2CppDependentHandle dn2cpp_dependenthandle_alloc(Dn2CppObject* target, Dn2CppObject* dependent);
int32_t dn2cpp_dependenthandle_is_allocated(Dn2CppDependentHandle h);
Dn2CppObject* dn2cpp_dependenthandle_target(Dn2CppDependentHandle h);
Dn2CppObject* dn2cpp_dependenthandle_target_and_dependent(Dn2CppDependentHandle h, Dn2CppObject** dependent);
void dn2cpp_dependenthandle_set_target_null(Dn2CppDependentHandle h);
void dn2cpp_dependenthandle_set_dependent(Dn2CppDependentHandle h, Dn2CppObject* dependent);
void dn2cpp_dependenthandle_free(Dn2CppDependentHandle* h);      // retires the cell + zeroes *h
void dn2cpp_dependenthandle_free_value(Dn2CppDependentHandle h); // rvalue receiver: retires the cell only

// Environment.TickCount64 — monotonic milliseconds since an arbitrary origin
// (std::chrono::steady_clock; the real body is the GetLowResolutionTimestamp
// QCall). Environment.TickCount is plain IL truncating this to int32.
int64_t dn2cpp_tickcount64();

// Thread.GetCurrentProcessorId — a partition-selection HINT (the BCL contract
// allows any value). Each thread gets a stable round-robin id in
// [0, hardware_concurrency); the real body is ProcessorIdCache over the
// SchedGetCpu P/Invoke plus a refresh-rate heuristic.
int32_t dn2cpp_current_processor_id();

extern const Dn2CppTypeInfo dn2cpp_timespan_type;
extern const Dn2CppTypeInfo dn2cpp_datetime_type;
extern const Dn2CppTypeInfo dn2cpp_datetimeoffset_type;
extern const Dn2CppTypeInfo dn2cpp_dateonly_type;
extern const Dn2CppTypeInfo dn2cpp_timeonly_type;

// Floating-point factories truncate fractional ticks. Multiply and Divide round to even.
Dn2CppTimeSpan dn2cpp_timespan_from_ticks(int64_t ticks);
Dn2CppTimeSpan dn2cpp_timespan_from_hms(int32_t h, int32_t m, int32_t s);
Dn2CppTimeSpan dn2cpp_timespan_from_dhms(int32_t d, int32_t h, int32_t m, int32_t s);
Dn2CppTimeSpan dn2cpp_timespan_from_dhmsms(int32_t d, int32_t h, int32_t m, int32_t s, int32_t ms, int32_t us = 0);
Dn2CppTimeSpan dn2cpp_timespan_from_integer(int64_t value, int64_t ticksPerUnit);
Dn2CppTimeSpan dn2cpp_timespan_from_parts(int32_t d, int32_t h, int64_t m, int64_t s, int64_t ms, int64_t us);
Dn2CppTimeSpan dn2cpp_timespan_from_unit(double value, int64_t ticksPerUnit);
Dn2CppTimeSpan dn2cpp_timespan_add(Dn2CppTimeSpan a, Dn2CppTimeSpan b);
Dn2CppTimeSpan dn2cpp_timespan_sub(Dn2CppTimeSpan a, Dn2CppTimeSpan b);
Dn2CppTimeSpan dn2cpp_timespan_mul(Dn2CppTimeSpan a, double factor);
Dn2CppTimeSpan dn2cpp_timespan_div(Dn2CppTimeSpan a, double divisor);
double dn2cpp_timespan_ratio(Dn2CppTimeSpan a, Dn2CppTimeSpan b);
Dn2CppTimeSpan dn2cpp_timespan_neg(Dn2CppTimeSpan a);
Dn2CppTimeSpan dn2cpp_timespan_duration(Dn2CppTimeSpan a);
int32_t dn2cpp_timespan_cmp(Dn2CppTimeSpan a, Dn2CppTimeSpan b);
// Component properties carry the sign of the whole span (Days/Hours/... of a
// negative TimeSpan are all <= 0), matching .NET.
int32_t dn2cpp_timespan_days(Dn2CppTimeSpan a);
int32_t dn2cpp_timespan_hours(Dn2CppTimeSpan a);
int32_t dn2cpp_timespan_minutes(Dn2CppTimeSpan a);
int32_t dn2cpp_timespan_seconds(Dn2CppTimeSpan a);
int32_t dn2cpp_timespan_milliseconds(Dn2CppTimeSpan a);
double  dn2cpp_timespan_total(Dn2CppTimeSpan a, int64_t ticksPerUnit);
// Default ToString: the culture-independent "c" format
// [-][d'.']hh':'mm':'ss['.'fffffff] (fraction shown only when non-zero, 7 digits).
Dn2CppString* dn2cpp_timespan_to_string(Dn2CppTimeSpan a);
int32_t dn2cpp_timespan_hash(Dn2CppTimeSpan a);
// ToString(format) — InvariantCulture. Standard specifiers "c"/"t"/"T" (the
// constant format), "g" (general short), "G" (general long); otherwise treated as a
// custom format string (d/h/m/s/f/F specifiers, ' " quotes, \ escape). null/empty == "c".
Dn2CppString* dn2cpp_timespan_format(Dn2CppTimeSpan a, Dn2CppString* fmt);
// Parse / TryParse / ParseExact — InvariantCulture. The try_* forms return
// false on a malformed input (back TryParse); the throwing wrappers raise
// FormatException (back Parse). Parse reads the general invariant form
// [-]{d | [d.]hh:mm[:ss[.fffffff]]}; ParseExact reads the c/t/T standard or a custom
// format (d/h/m/s/f/F). Out-of-range components fail (TryParse false / Parse throw).
bool dn2cpp_timespan_try_parse(Dn2CppString* s, Dn2CppTimeSpan* out);
bool dn2cpp_timespan_try_parse_exact(Dn2CppString* s, Dn2CppString* fmt, Dn2CppTimeSpan* out);
Dn2CppTimeSpan dn2cpp_timespan_parse(Dn2CppString* s);
Dn2CppTimeSpan dn2cpp_timespan_parse_exact(Dn2CppString* s, Dn2CppString* fmt);

// DateTime ctors. The ymd* forms compute ticks from the proleptic Gregorian
// calendar; `kind` is the DateTimeKind int. Each raises .NET's exception for the
// argument .NET refuses first: the ticks, then the kind; or the kind, the date, the
// clock, then the millisecond.
Dn2CppDateTime dn2cpp_datetime_from_ticks(int64_t ticks, int32_t kind);
// Windows FILETIME (100ns since 1601-01-01 UTC) <-> DateTime.ticks. FromFileTimeUtc validates
// fileTime's range (throws ArgumentOutOfRangeException like the real BCL); ToFileTimeUtc
// converts a Local-kind value first (Unspecified's ticks pass through as-is — matches the real
// BCL's ToFileTimeUtc, a deliberate asymmetry vs. ToUniversalTime) and throws if the result
// would be negative (a DateTime before 1601-01-01).
Dn2CppDateTime dn2cpp_datetime_from_file_time_utc(int64_t fileTime);
Dn2CppDateTime dn2cpp_datetime_from_binary(int64_t data);
int64_t dn2cpp_datetime_to_binary(Dn2CppDateTime value);
int64_t dn2cpp_datetime_to_file_time_utc(Dn2CppDateTime a);
Dn2CppDateTime dn2cpp_datetime_ymd(int32_t y, int32_t mo, int32_t d, int32_t kind);
Dn2CppDateTime dn2cpp_datetime_ymdhms(int32_t y, int32_t mo, int32_t d, int32_t h, int32_t mi, int32_t s, int32_t kind);
Dn2CppDateTime dn2cpp_datetime_ymdhmsms(int32_t y, int32_t mo, int32_t d, int32_t h, int32_t mi, int32_t s, int32_t ms, int32_t kind);
Dn2CppDateTime dn2cpp_datetime_ymdhmsmsus(int32_t y, int32_t mo, int32_t d, int32_t h,
    int32_t mi, int32_t s, int32_t ms, int32_t us, int32_t kind);
void dn2cpp_datetime_check_millisecond(int32_t ms);
Dn2CppDateTime dn2cpp_datetime_add_constructor_microseconds(Dn2CppDateTime a, int32_t us, int32_t kind);
Dn2CppDateTime dn2cpp_datetime_from_oadate(double value);
double dn2cpp_datetime_to_oadate(Dn2CppDateTime a);
int32_t dn2cpp_datetime_compare_object(Dn2CppDateTime a, Dn2CppObject* b);
int32_t dn2cpp_datetime_equals_object(Dn2CppDateTime a, Dn2CppObject* b);
Dn2CppArrayRef* dn2cpp_datetime_get_formats(Dn2CppDateTime a, int32_t format, const Dn2CppTypeInfo* arrType);
bool dn2cpp_datetime_try_parse_exact_multi(Dn2CppString* s, Dn2CppArrayRef* formats, Dn2CppDateTime* out, int32_t styles);
int32_t dn2cpp_datetime_year(Dn2CppDateTime a);
int32_t dn2cpp_datetime_month(Dn2CppDateTime a);
int32_t dn2cpp_datetime_day(Dn2CppDateTime a);
int32_t dn2cpp_datetime_hour(Dn2CppDateTime a);
int32_t dn2cpp_datetime_minute(Dn2CppDateTime a);
int32_t dn2cpp_datetime_second(Dn2CppDateTime a);
int32_t dn2cpp_datetime_millisecond(Dn2CppDateTime a);
int32_t dn2cpp_datetime_dayofweek(Dn2CppDateTime a);   // 0=Sunday .. 6=Saturday
int32_t dn2cpp_datetime_dayofyear(Dn2CppDateTime a);   // 1-based
void dn2cpp_datetime_get_date(Dn2CppDateTime a, int32_t* year, int32_t* month, int32_t* day);
void dn2cpp_datetime_get_time(Dn2CppDateTime a, int32_t* hour, int32_t* minute, int32_t* second);
void dn2cpp_datetime_get_time_ms(Dn2CppDateTime a, int32_t* hour, int32_t* minute, int32_t* second, int32_t* millisecond);
void dn2cpp_datetime_get_time_precise(Dn2CppDateTime a, int32_t* hour, int32_t* minute, int32_t* second, int32_t* tick);
// AddTicks is exact; Add*(double) truncates value*ticksPerUnit toward zero (no
// millisecond rounding); AddMonths/AddYears clamp the day to the target month.
Dn2CppDateTime dn2cpp_datetime_add_ticks(Dn2CppDateTime a, int64_t ticks, const char* paramName);
Dn2CppDateTime dn2cpp_datetime_subtract_ticks(Dn2CppDateTime a, int64_t ticks, const char* paramName);
Dn2CppDateTime dn2cpp_datetime_add_unit(Dn2CppDateTime a, double value, int64_t ticksPerUnit);
Dn2CppDateTime dn2cpp_datetime_add_months(Dn2CppDateTime a, int32_t months);
Dn2CppDateTime dn2cpp_datetime_add_years(Dn2CppDateTime a, int32_t years);
int32_t dn2cpp_datetime_cmp(Dn2CppDateTime a, Dn2CppDateTime b); // by ticks (ignores Kind, matching .NET)
int32_t dn2cpp_datetime_is_leap_year(int32_t y);
int32_t dn2cpp_datetime_days_in_month(int32_t y, int32_t mo);
// Default ToString: the InvariantCulture "G" pattern MM/dd/yyyy HH:mm:ss.
Dn2CppString* dn2cpp_datetime_to_string(Dn2CppDateTime a);
// Convert.ToString and IConvertible.ToString consume the supplied date provider.
// The image registers only the closed CoreLib methods demanded by its calls.
// Bridge span fields explicitly to keep generated struct types out of the PAL.
using Dn2CppDateToString = Dn2CppString* (*)(Dn2CppDateTime, Dn2CppString*, Dn2CppObject*);
using Dn2CppDateToChars = int32_t (*)(Dn2CppDateTime, Dn2CppItfCharSpan, int32_t*, Dn2CppItfCharSpan, Dn2CppObject*);
using Dn2CppDateToBytes = int32_t (*)(Dn2CppDateTime, Dn2CppItfByteSpan, int32_t*, Dn2CppItfCharSpan, Dn2CppObject*);
extern Dn2CppDateToString dn2cpp_date_to_string;
extern Dn2CppDateToChars dn2cpp_date_to_chars;
extern Dn2CppDateToBytes dn2cpp_date_to_bytes;
Dn2CppString* dn2cpp_convert_datetime_to_string(Dn2CppDateTime value, Dn2CppObject* provider);
int32_t dn2cpp_datetime_hash(Dn2CppDateTime a);
// ToString(format) — InvariantCulture. A single-char standard specifier
// (d/D/f/F/g/G/M/m/O/o/R/r/s/t/T/u/Y/y) expands to its invariant pattern; anything
// longer is a custom format string (y/M/d/H/h/m/s/f/F/t/g/K specifiers, ' " quotes,
// \ escape, % single-specifier). null/empty == "G". Time-zone offset (z/zzz) and the
// "U" specifier are carve-outs (no time-zone model — invariant only).
Dn2CppString* dn2cpp_datetime_format(Dn2CppDateTime a, Dn2CppString* fmt);
// Parse / TryParse / ParseExact — InvariantCulture. Parse reads ISO or US dates with
// optional time, or HH:mm[:ss[.fffffff]] alone. ParseExact reads custom formats or
// a single-char standard specifier. Time alone uses today's local date, or 0001-01-01
// with NoCurrentDateDefault. Partial exact dates use the local year if it is missing
// and 1 for a missing month or day. Exact z/K offsets project to local time, or
// to UTC with AdjustToUniversal (or RoundtripKind with a K 'Z' marker).
bool dn2cpp_datetime_try_parse(Dn2CppString* s, Dn2CppDateTime* out, int32_t styles = 0);
bool dn2cpp_datetime_try_parse_exact(Dn2CppString* s, Dn2CppString* fmt, Dn2CppDateTime* out, int32_t styles = 0);
Dn2CppDateTime dn2cpp_datetime_parse(Dn2CppString* s, int32_t styles = 0);
Dn2CppDateTime dn2cpp_datetime_parse_exact(Dn2CppString* s, Dn2CppString* fmt, int32_t styles = 0);
Dn2CppDateTime dn2cpp_datetime_parse_exact_multi(Dn2CppString* s, Dn2CppArrayRef* formats, int32_t styles);
// Convert.ToDateTime(string/object): null -> DateTime.MinValue; a string parses
// (catchable FormatException on bad input), a boxed DateTime passes through.
Dn2CppDateTime dn2cpp_convert_str_to_datetime(Dn2CppString* s);
Dn2CppDateTime dn2cpp_convert_obj_to_datetime(Dn2CppObject* v);
// Wall clock. Gates check clock-dependent results using invariants (Kind, a sane
// year range, Today at midnight), not an exact instant.
// Now/Today read local time (Kind=Local); UtcNow reads UTC (Kind=Utc).
Dn2CppDateTime dn2cpp_datetime_now();
Dn2CppDateTime dn2cpp_datetime_utc_now();
Dn2CppDateTime dn2cpp_datetime_today();
// Time-zone conversion against the host's local zone (DST included). Like
// the wall-clock helpers above these are host-dependent, so gates assert only
// round-trip / Kind invariants. to_local: Utc/Unspecified -> Local; an already-
// Local value is returned unchanged. to_universal: Local/Unspecified -> Utc; an
// already-Utc value is returned unchanged. mktime / localtime_r apply the offset.
Dn2CppDateTime dn2cpp_datetime_to_local(Dn2CppDateTime a);
Dn2CppDateTime dn2cpp_datetime_to_universal(Dn2CppDateTime a);
// The host's UTC offset (whole minutes, DST included) for a local wall-clock instant,
// via mktime — the offset is (clock instant - UTC instant). Backs the DateTimeOffset
// ctor / implicit conversion from a Local/Unspecified DateTime.
int32_t dn2cpp_local_offset_minutes(Dn2CppDateTime localClock);

// System.DateTimeOffset (core value type + properties + Unix time +
// equality/comparison + default ToString + conversions; all deterministic). The clock
// ticks + offset model means component properties (Year..Ticks) read the clock, while
// ordering/equality/Unix time read the UTC instant. InvariantCulture only; named /
// historical time zones stay a carve-out (host local zone only).
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_make(int64_t clockTicks, int32_t offsetMinutes);
int32_t dn2cpp_datetimeoffset_validate_offset(Dn2CppTimeSpan offset);
Dn2CppDateTime dn2cpp_datetimeoffset_validate_date(Dn2CppDateTime clock, Dn2CppTimeSpan offset);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_from_ticks(int64_t clockTicks, Dn2CppTimeSpan offset);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_from_parts(int32_t y, int32_t mo, int32_t d,
    int32_t h, int32_t mi, int32_t s, int32_t ms, int32_t hasMs, Dn2CppTimeSpan offset);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_from_datetime(Dn2CppDateTime dt);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_from_dt_offset(Dn2CppDateTime dt, Dn2CppTimeSpan offset);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_to_offset(Dn2CppDateTimeOffset d, Dn2CppTimeSpan offset);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_to_local(Dn2CppDateTimeOffset d);
Dn2CppDateTime dn2cpp_datetimeoffset_clock(Dn2CppDateTimeOffset d);   // DateTime property (Kind=Unspecified)
Dn2CppDateTime dn2cpp_datetimeoffset_utc(Dn2CppDateTimeOffset d);     // UtcDateTime property (Kind=Utc)
Dn2CppTimeSpan dn2cpp_datetimeoffset_offset(Dn2CppDateTimeOffset d);  // Offset property
int64_t dn2cpp_datetimeoffset_utc_ticks(Dn2CppDateTimeOffset d);
int32_t dn2cpp_datetimeoffset_cmp(Dn2CppDateTimeOffset a, Dn2CppDateTimeOffset b);
int32_t dn2cpp_datetimeoffset_equals(Dn2CppDateTimeOffset a, Dn2CppDateTimeOffset b);
int32_t dn2cpp_datetimeoffset_hash(Dn2CppDateTimeOffset d);
int64_t dn2cpp_datetimeoffset_to_unix_seconds(Dn2CppDateTimeOffset d);
int64_t dn2cpp_datetimeoffset_to_unix_millis(Dn2CppDateTimeOffset d);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_from_unix_seconds(int64_t s);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_from_unix_millis(int64_t ms);
Dn2CppString* dn2cpp_datetimeoffset_to_string(Dn2CppDateTimeOffset d);
// DateTimeOffset: formatting / parsing / arithmetic / wall clock,
// reusing the DateTime formatter/parser. ToString(format) renders the clock components
// for every standard specifier and custom format, with the value's own offset rendered
// by z/zz/zzz/K; the universal specifiers 'R'/'r'/'u' render the UTC instant instead.
// Parse/ParseExact capture an explicit offset ([+-]HH[:]mm or 'Z'=UTC); a missing offset
// falls back to the host local offset (non-deterministic, like Now). Add* keep the offset
// and operate on the clock (= ClockDateTime arithmetic). Now/UtcNow are the only
// non-deterministic helpers (host clock + zone) — gates assert invariants only.
Dn2CppString* dn2cpp_datetimeoffset_format(Dn2CppDateTimeOffset d, Dn2CppString* fmt);
bool dn2cpp_datetimeoffset_try_parse(Dn2CppString* s, Dn2CppDateTimeOffset* out, int32_t styles = 0);
bool dn2cpp_datetimeoffset_try_parse_exact(Dn2CppString* s, Dn2CppString* fmt, Dn2CppDateTimeOffset* out, int32_t styles = 0);
// TryParseExact(input, string[] formats, ...): first format that matches wins.
bool dn2cpp_datetimeoffset_try_parse_exact_multi(Dn2CppString* s, Dn2CppArrayRef* formats, Dn2CppDateTimeOffset* out, int32_t styles = 0);
// Frozen DTFI tables use precise String[] identities. Managed getters clone the
// shared name/pattern arrays before returning them through the public API.
Dn2CppArrayRef* dn2cpp_dtfi_invariant_month_names(const Dn2CppTypeInfo* arrType, bool abbreviated);
Dn2CppArrayRef* dn2cpp_dtfi_invariant_day_names(const Dn2CppTypeInfo* arrType, int32_t width);
Dn2CppArrayRef* dn2cpp_dtfi_invariant_patterns(const Dn2CppTypeInfo* arrType, int32_t kind);
Dn2CppArrayRef* dn2cpp_dtfi_invariant_abbrev_day_names(const Dn2CppTypeInfo* arrType);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_parse(Dn2CppString* s, int32_t styles = 0);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_parse_exact(Dn2CppString* s, Dn2CppString* fmt, int32_t styles = 0);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_parse_exact_multi(Dn2CppString* s, Dn2CppArrayRef* formats, int32_t styles);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_add_ticks(Dn2CppDateTimeOffset d, int64_t ticks, const char* paramName);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_subtract_ticks(Dn2CppDateTimeOffset d, int64_t ticks, const char* paramName);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_add_unit(Dn2CppDateTimeOffset d, double value, int64_t ticksPerUnit);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_add_months(Dn2CppDateTimeOffset d, int32_t months);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_add_years(Dn2CppDateTimeOffset d, int32_t years);
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_now();
Dn2CppDateTimeOffset dn2cpp_datetimeoffset_utc_now();

// System.DateOnly. A day number (days since 0001-01-01); the date
// components reuse the DateTime proleptic-Gregorian calendar helpers (ticks = dayNumber
// * ticks-per-day). DayOfWeek is 0=Sunday..6=Saturday; DayOfYear is 1-based. AddMonths/
// AddYears clamp the day to the target month (Jan 31 + 1 month -> Feb 28), like DateTime.
Dn2CppDateOnly dn2cpp_dateonly_from_daynum(int32_t dayNumber);
Dn2CppDateOnly dn2cpp_dateonly_ymd(int32_t y, int32_t mo, int32_t d);
Dn2CppDateOnly dn2cpp_dateonly_from_datetime(Dn2CppDateTime dt);
int32_t dn2cpp_dateonly_year(Dn2CppDateOnly d);
int32_t dn2cpp_dateonly_month(Dn2CppDateOnly d);
int32_t dn2cpp_dateonly_day(Dn2CppDateOnly d);
int32_t dn2cpp_dateonly_dayofweek(Dn2CppDateOnly d);
int32_t dn2cpp_dateonly_dayofyear(Dn2CppDateOnly d);
Dn2CppDateOnly dn2cpp_dateonly_add_days(Dn2CppDateOnly d, int32_t days);
Dn2CppDateOnly dn2cpp_dateonly_add_months(Dn2CppDateOnly d, int32_t months);
Dn2CppDateOnly dn2cpp_dateonly_add_years(Dn2CppDateOnly d, int32_t years);
int32_t dn2cpp_dateonly_cmp(Dn2CppDateOnly a, Dn2CppDateOnly b);
int32_t dn2cpp_dateonly_hash(Dn2CppDateOnly d); // == _dayNumber (matches DateOnly.GetHashCode)
// Default ToString(): the InvariantCulture short-date pattern "MM/dd/yyyy" (the "d" format).
Dn2CppString* dn2cpp_dateonly_to_string(Dn2CppDateOnly d);
// ToString(format) — InvariantCulture. Standard date specifiers d/D/M/m/O/o/R/r/Y/y expand
// to their invariant date-only patterns (unlike DateTime, no time component); anything longer
// is a custom format rendered by the shared date/time formatter (time specifiers render as 0 —
// a carve-out; .NET DateOnly throws on them). null/empty == "d".
Dn2CppString* dn2cpp_dateonly_format(Dn2CppDateOnly d, Dn2CppString* fmt);
// Parse / TryParse / ParseExact — InvariantCulture. Reuse the DateTime parser and keep the
// date part (a time component in the input is accepted and dropped — a carve-out; .NET throws).
bool dn2cpp_dateonly_try_parse(Dn2CppString* s, Dn2CppDateOnly* out);
bool dn2cpp_dateonly_try_parse_exact(Dn2CppString* s, Dn2CppString* fmt, Dn2CppDateOnly* out);
Dn2CppDateOnly dn2cpp_dateonly_parse(Dn2CppString* s);
Dn2CppDateOnly dn2cpp_dateonly_parse_exact(Dn2CppString* s, Dn2CppString* fmt);

// System.TimeOnly. A time within a day, stored as a tick count since
// midnight (0..863999999999). Component getters reuse the tick scale; Add* wrap within
// 24h; TimeOnly - TimeOnly is the wrapped elapsed TimeSpan ((a-b+day)%day).
Dn2CppTimeOnly dn2cpp_timeonly_from_ticks(int64_t ticks);
Dn2CppTimeOnly dn2cpp_timeonly_hms(int32_t h, int32_t m, int32_t s);
Dn2CppTimeOnly dn2cpp_timeonly_hmsms(int32_t h, int32_t m, int32_t s, int32_t ms, int32_t us = 0);
Dn2CppTimeOnly dn2cpp_timeonly_from_timespan(Dn2CppTimeSpan ts);
Dn2CppTimeOnly dn2cpp_timeonly_from_datetime(Dn2CppDateTime dt);
int32_t dn2cpp_timeonly_hour(Dn2CppTimeOnly t);
int32_t dn2cpp_timeonly_minute(Dn2CppTimeOnly t);
int32_t dn2cpp_timeonly_second(Dn2CppTimeOnly t);
int32_t dn2cpp_timeonly_millisecond(Dn2CppTimeOnly t);
Dn2CppTimeOnly dn2cpp_timeonly_add(Dn2CppTimeOnly t, int64_t deltaTicks, int32_t* wrappedDays = nullptr);
Dn2CppTimeOnly dn2cpp_timeonly_add_unit(Dn2CppTimeOnly t, double value, int64_t ticksPerUnit, int32_t* wrappedDays = nullptr);
int32_t dn2cpp_timeonly_is_between(Dn2CppTimeOnly t, Dn2CppTimeOnly start, Dn2CppTimeOnly end);
Dn2CppTimeSpan dn2cpp_timeonly_diff(Dn2CppTimeOnly a, Dn2CppTimeOnly b);            // (a-b+day)%day
int32_t dn2cpp_timeonly_cmp(Dn2CppTimeOnly a, Dn2CppTimeOnly b);
int32_t dn2cpp_timeonly_hash(Dn2CppTimeOnly t);
// Default ToString(): the InvariantCulture short-time pattern "HH:mm" (the "t" format).
Dn2CppString* dn2cpp_timeonly_to_string(Dn2CppTimeOnly t);
// ToString(format) — InvariantCulture. Standard t/T/o/O/r/R expand to their invariant
// time patterns; anything longer is a custom format rendered by the shared formatter.
Dn2CppString* dn2cpp_timeonly_format(Dn2CppTimeOnly t, Dn2CppString* fmt);
// Parse / TryParse / ParseExact — InvariantCulture. Parse reads [H]H:mm[:ss[.fffffff]] with an
// optional AM/PM; ParseExact reuses the DateTime custom parser with a fixed date prefix.
bool dn2cpp_timeonly_try_parse(Dn2CppString* s, Dn2CppTimeOnly* out);
bool dn2cpp_timeonly_try_parse_exact(Dn2CppString* s, Dn2CppString* fmt, Dn2CppTimeOnly* out);
Dn2CppTimeOnly dn2cpp_timeonly_parse(Dn2CppString* s);
Dn2CppTimeOnly dn2cpp_timeonly_parse_exact(Dn2CppString* s, Dn2CppString* fmt);
// Enum numeric fallback (no member name matched, or a numeric specifier). Unlike
// a plain integer, an enum's hex zero-pads to the underlying type's width (2 hex
// digits per byte): `((Color)2).ToString("X")` is "00000002" for an int-backed
// enum. `byteWidth`/`isSigned` describe the underlying type.
Dn2CppString* dn2cpp_format_enum(int64_t v, int32_t byteWidth, int32_t isSigned, Dn2CppString* fmt);
// True when `fmt` is a numeric specifier (D/d/X/x) — for an enum hole this means
// "render the underlying value", not the member name.
bool dn2cpp_fmt_numeric(Dn2CppString* fmt);
// Combine the set flags of a [Flags] enum value into "A, B, C" (ascending by
// value), like .NET. `vals`/`names` are the enum's members sorted by descending
// unsigned value. Returns null when the value has leftover bits (caller renders
// the decimal) or is 0 with no zero-named member.
Dn2CppString* dn2cpp_enum_flags_to_string(int32_t value, const int32_t* vals,
                                          Dn2CppString* const* names, int32_t count);
// The 64-bit twin, for a long/ulong-underlying [Flags] enum.
Dn2CppString* dn2cpp_enum_flags_to_string64(int64_t value, const int64_t* vals,
                                            Dn2CppString* const* names, int32_t count);
// A single UTF-16 code unit as a length-1 string (a `char` hole).
Dn2CppString* dn2cpp_char_to_string(char16_t c);
// A UTF-32 scalar as a string: one code unit for the BMP, a surrogate pair
// above it (char.ConvertFromUtf32; no range validation — see the intrinsic).
Dn2CppString* dn2cpp_string_from_utf32(int32_t cp);
// char classification over the full BMP. IsControl is C0/DEL/C1 (exactly the
// Unicode Cc set); IsPunctuation/IsSymbol test the P*/S* categories via the
// generated dn2cpp_char_unicode_category table; IsWhiteSpace is the .NET
// definition (Zs/Zl/Zp plus U+0009-000D and U+0085) — distinct from the
// ASCII-only dn2cpp_is_ws the numeric parsers trim with. GetNumericValue is
// the generated BMP table in dn2cpp_char_numeric.cpp (-1.0 = no value).
int32_t dn2cpp_char_is_control(char16_t c);
int32_t dn2cpp_char_is_punctuation(char16_t c);
int32_t dn2cpp_char_is_symbol(char16_t c);
// IsWhiteSpace is defined INLINE (no build uses LTO): the Trim / split /
// whitespace-scan loops call it per character, and the Latin-1 arm — the hot
// one — folds to a few compares at the call site.
inline int32_t dn2cpp_char_is_whitespace(char16_t c)
{
    // The .NET char.IsWhiteSpace definition: the separator categories
    // Zs/Zl/Zp plus the Cc members U+0009-000D and U+0085. Latin-1 is an
    // explicit set (only U+0020 and U+00A0 are Zs there); above it the
    // category table decides.
    if (c <= 0xFF)
        return (c == u' ' || (c >= u'\t' && c <= u'\r') || c == 0x85 || c == 0xA0) ? 1 : 0;
    int32_t cat = dn2cpp_char_unicode_category(c);
    return (cat >= 11 && cat <= 13) ? 1 : 0;
}
double dn2cpp_char_get_numeric_value(char16_t c);
// Internal ASCII-whitespace test (space/tab/newline/CR/FF/VT) used by the
// numeric-parse scanners — deliberately distinct from char.IsWhiteSpace
// (.NET's number parser trims ASCII-only whitespace). Shared so the
// per-namespace intrinsic units (e.g. Convert parsing) scan identically.
bool dn2cpp_is_ws(char16_t c);
// Finalize: produce the Dn2CppString and release the builder's buffer.
Dn2CppString* dn2cpp_isb_to_string(Dn2CppISB* h);
// Copy the accumulated content without clearing the handler. This is
// DefaultInterpolatedStringHandler.ToString; ToStringAndClear uses the finalizer above.
Dn2CppString* dn2cpp_isb_copy_to_string(const Dn2CppISB* h);

// System.Text.StringBuilder — a heap (reference) growable UTF-16 buffer, modeled
// as an intrinsic rather than transpiling the real chunked corelib type (whose
// Append reaches Buffer.Memmove/InternalCall). ToString copies (does not reset),
// and the mutating members return the builder for fluent chaining.
struct Dn2CppSbChunk;
struct Dn2CppStringBuilder : Dn2CppObject
{
    char16_t* buf;
    int32_t length;
    int32_t capacity;
    int32_t maxCapacity;
    int32_t bufferSize;
    Dn2CppSbChunk* previousChunks;
    int32_t previousCount;
    int32_t previousSlots;
};
// TryFormat borrows the current chunk and can reenter the same builder.
struct Dn2CppSbFormatScope
{
    Dn2CppSbFormatScope* previous = nullptr;
    Dn2CppStringBuilder* builder = nullptr;
    char16_t* buffer = nullptr;
    int32_t start = 0;
    int32_t available = 0;
    bool retained = false;

    char16_t* borrow(Dn2CppStringBuilder* sb);
    void commit(Dn2CppStringBuilder* sb, int32_t newLength);
    ~Dn2CppSbFormatScope();
};
extern const Dn2CppTypeInfo dn2cpp_stringbuilder_type;
Dn2CppStringBuilder* dn2cpp_sb_new();
// P/Invoke exposes the managed Capacity as the native buffer length.
Dn2CppStringBuilder* dn2cpp_sb_new_cap(int32_t capacity);
Dn2CppStringBuilder* dn2cpp_sb_new_bounded(int32_t capacity, int32_t maxCapacity);
Dn2CppStringBuilder* dn2cpp_sb_new_str(Dn2CppString* s);
Dn2CppStringBuilder* dn2cpp_sb_new_str_cap(Dn2CppString* s, int32_t capacity);
Dn2CppStringBuilder* dn2cpp_sb_new_str_range(Dn2CppString* value, int32_t startIndex, int32_t length, int32_t capacity);
Dn2CppStringBuilder* dn2cpp_sb_move_chunks(Dn2CppStringBuilder* source);
Dn2CppStringBuilder* dn2cpp_sb_append_str(Dn2CppStringBuilder* sb, Dn2CppString* s);
Dn2CppStringBuilder* dn2cpp_sb_append_str_range(Dn2CppStringBuilder* sb, Dn2CppString* value,
                                            int32_t startIndex, int32_t count);
Dn2CppStringBuilder* dn2cpp_sb_append_char(Dn2CppStringBuilder* sb, char16_t c);
Dn2CppStringBuilder* dn2cpp_sb_append_int(Dn2CppStringBuilder* sb, int64_t v);
Dn2CppStringBuilder* dn2cpp_sb_append_uint(Dn2CppStringBuilder* sb, uint64_t v);
Dn2CppStringBuilder* dn2cpp_sb_append_repeat(Dn2CppStringBuilder* sb, char16_t value, int32_t repeatCount);
// Appends Environment.NewLine ("\r\n" on Windows, "\n" elsewhere) — used by the
// AppendLine() family instead of a single append_char('\n'), so StringBuilder's
// line terminator matches Console.WriteLine's on every platform.
Dn2CppStringBuilder* dn2cpp_sb_append_newline(Dn2CppStringBuilder* sb);
Dn2CppString* dn2cpp_sb_tostring(Dn2CppStringBuilder* sb);
inline int32_t dn2cpp_sb_length(Dn2CppStringBuilder* sb)
{
    return sb->length;
}
int32_t dn2cpp_sb_capacity(Dn2CppStringBuilder* sb);
void dn2cpp_sb_set_capacity(Dn2CppStringBuilder* sb, int32_t value);
bool dn2cpp_sb_equals_chars(Dn2CppStringBuilder* sb, const char16_t* data, int32_t length);
bool dn2cpp_sb_equals(Dn2CppStringBuilder* sb, Dn2CppStringBuilder* other);
// StringBuilder.CopyTo(int sourceIndex, char[] destination, int destinationIndex,
// int count): destination validation precedes the count's sign and source window.
void dn2cpp_sb_copy_to(Dn2CppStringBuilder* sb, int32_t sourceIndex, Dn2CppArrayN* dest,
                       int32_t destinationIndex, int32_t count);
void dn2cpp_sb_copy_to_span(Dn2CppStringBuilder* sb, int32_t sourceIndex, char16_t* dest,
                            int32_t destLength, int32_t count);
Dn2CppStringBuilder* dn2cpp_sb_clear(Dn2CppStringBuilder* sb);
// Insert (string/char at index), Remove (count chars at start) and Replace
// (char or string, all occurrences) over the growable UTF-16 buffer; validation
// failures throw the catchable managed exception the BCL member specifies.
Dn2CppStringBuilder* dn2cpp_sb_insert_str(Dn2CppStringBuilder* sb, int32_t index, Dn2CppString* value);
Dn2CppStringBuilder* dn2cpp_sb_insert_chars(Dn2CppStringBuilder* sb, int32_t index, const char16_t* chars, int32_t length);
Dn2CppStringBuilder* dn2cpp_sb_insert_char(Dn2CppStringBuilder* sb, int32_t index, char16_t c);
Dn2CppStringBuilder* dn2cpp_sb_remove(Dn2CppStringBuilder* sb, int32_t start, int32_t count);
Dn2CppStringBuilder* dn2cpp_sb_replace_char(Dn2CppStringBuilder* sb, char16_t oldc, char16_t newc);
Dn2CppStringBuilder* dn2cpp_sb_replace_str(Dn2CppStringBuilder* sb, Dn2CppString* oldValue, Dn2CppString* newValue);
Dn2CppStringBuilder* dn2cpp_sb_replace_chars(Dn2CppStringBuilder* sb, const char16_t* oldValue, int32_t oldLength,
    const char16_t* newValue, int32_t newLength, int32_t startIndex, int32_t count);
// The remaining StringBuilder surface: range Replace (a match must lie fully
// inside [startIndex, startIndex + count)), raw char-run / char[]-slice /
// StringBuilder Appends, repeated Insert, the Length setter (a grow zero-pads),
// the indexer (the getter throws IndexOutOfRange, the setter ArgumentOutOfRange
// — .NET's asymmetry) and grow-only exact-size EnsureCapacity.
Dn2CppStringBuilder* dn2cpp_sb_replace_str_range(Dn2CppStringBuilder* sb, Dn2CppString* oldValue,
                                                 Dn2CppString* newValue, int32_t startIndex, int32_t count);
Dn2CppStringBuilder* dn2cpp_sb_replace_char_range(Dn2CppStringBuilder* sb, char16_t oldc, char16_t newc,
                                                  int32_t startIndex, int32_t count);
Dn2CppStringBuilder* dn2cpp_sb_append_chars(Dn2CppStringBuilder* sb, const char16_t* chars, int32_t count);
// Append validates slice signs before a null array; (null, 0, 0) is valid.
Dn2CppStringBuilder* dn2cpp_sb_append_char_arr(Dn2CppStringBuilder* sb, Dn2CppArrayN* arr,
                                               int32_t startIndex, int32_t charCount);
// Insert validates the index and a null array before slice signs.
Dn2CppStringBuilder* dn2cpp_sb_insert_char_arr(Dn2CppStringBuilder* sb, int32_t index, Dn2CppArrayN* arr,
                                               int32_t startIndex, int32_t charCount);
Dn2CppStringBuilder* dn2cpp_sb_append_sb(Dn2CppStringBuilder* sb, Dn2CppStringBuilder* value);
Dn2CppStringBuilder* dn2cpp_sb_append_sb_range(Dn2CppStringBuilder* sb, Dn2CppStringBuilder* value,
                                               int32_t startIndex, int32_t count);
Dn2CppStringBuilder* dn2cpp_sb_insert_str_count(Dn2CppStringBuilder* sb, int32_t index,
                                                Dn2CppString* value, int32_t count);
void dn2cpp_sb_set_length(Dn2CppStringBuilder* sb, int32_t value);
char16_t dn2cpp_sb_get_char(Dn2CppStringBuilder* sb, int32_t index);
void dn2cpp_sb_set_char(Dn2CppStringBuilder* sb, int32_t index, char16_t value);
int32_t dn2cpp_sb_ensure_capacity(Dn2CppStringBuilder* sb, int32_t capacity);

// P/Invoke StringBuilder marshalling. A StringBuilder argument
// is a caller-allocated [In,Out] buffer the native fills (the Win32 idiom, e.g.
// GetWindowText(sb, sb.Capacity)). _to_buffer copies the builder's current
// content into a GC-allocated, NUL-terminated native buffer sized for its
// Capacity (so the native can write up to Capacity chars); _from_buffer reads
// the (possibly mutated) buffer back up to its NUL and replaces the builder's
// content. Ansi (unicode == 0) marshals as UTF-8 on Unix, CharSet.Unicode
// (unicode != 0) as UTF-16, mirroring the string codecs. The buffer is
// GC-scanned, so no caller free; null builder -> null pointer.
void* dn2cpp_pinvoke_sb_to_buffer(Dn2CppStringBuilder* sb, int32_t unicode);
void dn2cpp_pinvoke_sb_from_buffer(Dn2CppStringBuilder* sb, void* buf, int32_t unicode);

// Hot update: load a Baked Patch Image (docs/BPI-FORMAT.md) and run its entry
// method in the runtime IL interpreter. Lowered from
// Dn2Cpp.Runtime.HotUpdate.Run(string). Defined in dn2cpp_interp.cpp, which the
// static archive only links into programs that call this.
void dn2cpp_hotupdate_run(Dn2CppString* bpiPath);

// Hot-update deployment drivers (lowered from Dn2Cpp.Runtime.HotUpdate.Load /
// LoadDirectory). _load loads a single BPI like _run but treats the entry
// method as optional: it runs only if present (a registration-only BPI is a
// valid deployment unit). _load_dir enumerates the regular `*.bpi` files
// (byte-wise, lowercase) of a directory, skips — with a stderr diagnostic —
// any whose header fails pre-validation (length / magic / formatVersion /
// baseImageAbiHash: stale patches after a base update are a routine state and
// must never block startup), then loads the survivors in ascending
// (patchVersion, byte-wise filename) order — the highest version registers
// last and wins name lookups — running each entry method if present, and
// returns the number of BPIs loaded. A missing or unopenable directory is the
// fresh-install state: returns 0. Failures past header pre-validation throw
// like a single-file load, leaving the earlier loads published (loading is
// per-BPI atomic, append-only).
void dn2cpp_hotupdate_load(Dn2CppString* bpiPath);
int32_t dn2cpp_hotupdate_load_dir(Dn2CppString* dirPath);

// Hot update: optional external allocation hook for the interpreter's `newobj`
// of a patch-declared type. An embedding layer registers it when fresh patch
// instances may need host-side backing the plain allocation path cannot
// provide — the Godot GDExtension layer backs a patch type deriving from a
// ClassDB-registered class with an engine object, mirroring what the AOT
// `new` path emits inline. The hook runs BEFORE the ctor chain (host state
// must exist when the ctor body runs); it must allocate GC-visible storage of
// `size` bytes and stamp `type` into the header, or return null to decline —
// the interpreter then performs its default GC allocation. Finalizer
// registration stays with the interpreter either way (driven by the
// type-info's inherited finalize entry). Defined in dn2cpp_gc.cpp so
// registering the hook never links the interpreter TU into a program that
// does not use hot update.
extern Dn2CppObject* (*dn2cpp_interp_alloc_hook)(const Dn2CppTypeInfo* type, size_t size);
void dn2cpp_interp_set_alloc_hook(Dn2CppObject* (*hook)(const Dn2CppTypeInfo* type, size_t size));

// One interpreter eval-stack slot as seen across the N2M trampoline boundary
// (the public mirror of the interpreter's internal slot union): i32 values are
// sign-extended into `i`, f32 values widened into `f`, references live in
// `ref`. Trampoline argument arrays are locals on the native stack, so their
// reference slots stay visible to the conservative collector.
union Dn2CppInterpSlot
{
    int64_t i;
    double f;
    void* ref;
};

// One pre-emitted N2M vtable trampoline: a native function with the AOT C++
// ABI of a base-image vtable slot whose body forwards into the interpreter
// (dn2cpp_interp_vcall). A --hotupdate-base build emits one per distinct
// (slot, signature shape) pair over the emitted vtables plus this registration
// table; the patch loader looks bridges up here when it applies a patch type's
// vtable overrides. The baked slot number is safe to freeze because every
// vtable slot's signature is hashed into the base-image ABI contract — a base
// rebuild that moves slots invalidates stale patches mechanically.
struct Dn2CppN2MTrampoline
{
    int32_t slot;         // the base-image vtable slot the bridge serves
    const char* sigShape; // "(paramTypes):retType" (the BPI sigShape rendering)
    const void* fn;       // the trampoline function
};

// Dispatches a patched vtable slot into the interpreter: called only from the
// emitted N2M trampolines, with args[0] = the receiver (an instance of a
// loader-constructed patch type) followed by the marshalled arguments.
// Resolves (receiver type-info, slot) to the overriding patch method and runs
// it; returns the method's result slot (zero for void). Defined in
// dn2cpp_interp.cpp (only hot-update-enabled programs link it).
Dn2CppInterpSlot dn2cpp_interp_vcall(int32_t slot, const Dn2CppInterpSlot* args, int32_t argCount);

// One pre-emitted N2M interface trampoline: a native function with the AOT C++
// ABI of a base-image interface method slot whose body forwards into the
// interpreter (dn2cpp_interp_itfcall). A --hotupdate-base build emits one per
// distinct (emitted interface, method slot) pair with a bridgeable signature,
// plus this registration table; the patch loader looks a bridge up here by
// (interface type-info, slot) when it builds a patch type's interface-dispatch
// map. Unlike vtable slots, an interface method's identity is (interface, slot)
// — the interface pointer disambiguates two interfaces sharing a slot number —
// so both are baked into the trampoline body and matched here.
struct Dn2CppN2MItfTrampoline
{
    const Dn2CppTypeInfo* itf; // the interface the bridge's method slot belongs to
    int32_t slot;              // the method slot within that interface
    const void* fn;            // the trampoline function
};

// Dispatches a patch type's interface-method implementation into the
// interpreter: called only from the emitted N2M interface trampolines, with
// args[0] = the receiver (an instance of a loader-constructed patch type)
// followed by the marshalled arguments. Resolves (receiver type-info, itf,
// slot) to the implementing patch method and runs it; returns the method's
// result slot (zero for void). Defined in dn2cpp_interp.cpp.
Dn2CppInterpSlot dn2cpp_interp_itfcall(const Dn2CppTypeInfo* itf, int32_t slot,
    const Dn2CppInterpSlot* args, int32_t argCount);

// One pre-emitted delegate bridge row, keyed by the delegate's type-info. A
// --hotupdate-base build emits one per bridgeable emitted delegate type into
// two registration tables (a delegate's Invoke signature is not a vtable/
// interface slot, so the type-info pointer disambiguates), each with a matching
// interp bridge function:
//   dn2cpp_n2m_delegate_thunks[] — the f_method a patch method bound into a
//   delegate carries: a native function with the delegate's Invoke C++ ABI
//   (a leading Dn2CppObject* target = the interpreter closure) that packs the
//   invoke arguments into interpreter slots and forwards into
//   dn2cpp_interp_dgcall (the closure carries the image + method + bound this).
//   dn2cpp_dg_invoke_bridges[] — the reverse: an interpreted Invoke on a
//   delegate hands its receiver + argument slots here, and the bridge unpacks
//   the slots into the Invoke C++ ABI and calls the delegate's own emitted
//   invoker (walking the multicast chain, dispatching each f_method) —
//   so a delegate wrapping either an interpreted or an AOT method invokes
//   correctly from patch code.
struct Dn2CppN2MDelegate
{
    const Dn2CppTypeInfo* dg; // the delegate type-info the bridge serves
    const void* fn;           // the bridge function
};

// Call imports retain their invocation ABI. Only delegate capture substitutes
// the nonvirtual Object entry or the managed-reference ABI of an adapted method.
struct Dn2CppInterpDelegateEntry
{
    void* fn;
    const Dn2CppDelegateMethodIdentity* identity;
};
struct Dn2CppInterpDelegateAdapter
{
    const void* methodRow;
    void* fn;
};

// The interpreter dispatch a delegate thunk forwards into: `closure` is the
// loader-built closure carried as the delegate's target (image + patch method
// index + bound `this`), `args` the marshalled invoke arguments (excluding the
// bound this). Prepends the bound this for an instance patch method, runs the
// method, and returns its result slot (zero for void). Defined in
// dn2cpp_interp.cpp (only hot-update-enabled programs link it).
Dn2CppInterpSlot dn2cpp_interp_dgcall(Dn2CppObject* closure,
    const Dn2CppInterpSlot* args, int32_t argCount);

void dn2cpp_console_writeline_empty();
void dn2cpp_console_writeline_str(Dn2CppString* s);
void dn2cpp_console_writeline_i4(int32_t v);
void dn2cpp_console_writeline_i8(int64_t v);
void dn2cpp_console_writeline_r8(double v);
void dn2cpp_console_writeline_r4(float v);
void dn2cpp_console_writeline_bool(int32_t v);
void dn2cpp_console_write_str(Dn2CppString* s);
void dn2cpp_console_write_i4(int32_t v);
void dn2cpp_console_write_i8(int64_t v);
void dn2cpp_console_write_r8(double v);
void dn2cpp_console_write_r4(float v);
void dn2cpp_console_write_bool(int32_t v);
intptr_t dn2cpp_console_stream_open(int32_t stream);
int32_t dn2cpp_console_stream_owned();
void dn2cpp_console_stream_close(intptr_t handle);
int32_t dn2cpp_console_stream_read(intptr_t handle, uint8_t* buffer, int32_t length);
void dn2cpp_console_stream_write(intptr_t handle, const uint8_t* buffer, int32_t length);

// Console.Error is the process stderr TextWriter. A TextWriter is an
// opaque handle carrying the destination FILE* stream (defined in the runtime .cpp);
// console code only passes it back to these dn2cpp_textwriter_* helpers — never
// dereferences it — so a forward declaration suffices in this public header (no
// <cstdio>). These mirror the dn2cpp_console_* (stdout) family above byte-for-byte,
// writing to the writer's stream instead, so Console.Error.Write/WriteLine produce the
// same text as Console.Write/WriteLine.
struct Dn2CppTextWriter;
Dn2CppTextWriter* dn2cpp_console_error();
void dn2cpp_textwriter_writeline_empty(Dn2CppTextWriter* w);
void dn2cpp_textwriter_writeline_str(Dn2CppTextWriter* w, Dn2CppString* s);
void dn2cpp_textwriter_writeline_i4(Dn2CppTextWriter* w, int32_t v);
void dn2cpp_textwriter_writeline_i8(Dn2CppTextWriter* w, int64_t v);
void dn2cpp_textwriter_writeline_r8(Dn2CppTextWriter* w, double v);
void dn2cpp_textwriter_writeline_r4(Dn2CppTextWriter* w, float v);
void dn2cpp_textwriter_writeline_bool(Dn2CppTextWriter* w, int32_t v);
void dn2cpp_textwriter_write_str(Dn2CppTextWriter* w, Dn2CppString* s);
void dn2cpp_textwriter_write_i4(Dn2CppTextWriter* w, int32_t v);
void dn2cpp_textwriter_write_i8(Dn2CppTextWriter* w, int64_t v);
void dn2cpp_textwriter_write_r8(Dn2CppTextWriter* w, double v);
void dn2cpp_textwriter_write_r4(Dn2CppTextWriter* w, float v);
void dn2cpp_textwriter_write_bool(Dn2CppTextWriter* w, int32_t v);

// Host companion process launcher; argv excludes the executable.
int32_t dn2cpp_tool_process_run(Dn2CppString* executable, Dn2CppArrayRef* arguments);
