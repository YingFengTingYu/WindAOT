#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <new>
#include <type_traits>

// A newer compiler can target the libstdc++ 4.8 headers in a glibc 2.17
// sysroot. Those headers lack is_trivially_copyable. Use the compiler's
// equivalent trait with pre-GCC 7 libstdc++, which has no _GLIBCXX_RELEASE.
template<class T>
#if defined(__GLIBCXX__) && !defined(_GLIBCXX_RELEASE)
using Dn2CppIsTriviallyCopyable = std::integral_constant<bool, __is_trivially_copyable(T)>;
#else
using Dn2CppIsTriviallyCopyable = std::is_trivially_copyable<T>;
#endif

struct Dn2CppString;
struct Dn2CppTypeReflection;
struct Dn2CppFieldInfo;
struct Dn2CppMethodInfo;
struct Dn2CppParamInfo;
struct Dn2CppPropInfo;
struct Dn2CppEventInfo;
struct Dn2CppAttrInfo;
struct Dn2CppEnumMember;

// Every image references its metadata schema so an older runtime fails to
// link instead of decoding packed fields or type registry entries incorrectly.
extern const uint8_t dn2cpp_metadata_row_layout_v18;

// No pointers: even equal-shaped methods keep their own declaring type and invoke target.
struct Dn2CppPackedMethodShape
{
    uint32_t nameAndModifierFlag;
    int32_t metadataToken;
    int32_t vtableSlot;
    uint16_t ilAttrs, ilImplAttrs, paramCount, genericParamCount;
};

// Generated names index one image-wide table; adjacent blocks use pointers.
struct Dn2CppMetadataText
{
    const char* names;
    const uint32_t* nameOffsets;
    std::size_t nameCount;
    const Dn2CppPackedMethodShape* methodShapes;
    std::size_t methodShapeCount;
};

struct Dn2CppMetadataBlock
{
    const void* pointers;
    const Dn2CppMetadataText* text;
    // The block's emitted method and constructor tables: the packed records
    // known to live as long as the image.
    const uint8_t* methodRecords;
    std::size_t methodRecordsSize;
    const uint8_t* ctorRecords;
    std::size_t ctorRecordsSize;
};
// Generated image blocks need just the pointer pool. Adjacent/local records
// retain the full Dn2CppMetadataBlock layout above.
struct Dn2CppMetadataExtent
{
    const uint8_t* records;
    std::size_t size;
};
struct Dn2CppMetadataExtentGroup
{
    uint32_t firstExtent, mask; // two presence bits (method, ctor) per block
};
// Method runs are a static image encoding. All pointer indices refer to
// the original block. The table's first byte, not its tagged handle, is
// the origin of a four-byte row sequence.
struct Dn2CppMethodRunItem
{
    uint16_t parameters, target, arguments;
};
struct Dn2CppMethodRun
{
    const uint8_t* records;
    uint32_t block, first;
    int32_t rootToken;
    uint16_t count, shape, owner, result, invoker, formals, signature, attrs, depth, limit;
};
struct Dn2CppMethodRunDirectory
{
    const Dn2CppMethodRun* runs;
    uint32_t count;
    const Dn2CppMethodRunItem* items;
    uint32_t itemCount;
};
struct Dn2CppMetadataImage
{
    const Dn2CppMetadataText* text;
    const Dn2CppMetadataExtentGroup* groups;
    const Dn2CppMetadataExtent* extents;
    const uint64_t* presenceMasks;
    std::size_t presenceCount;
    const Dn2CppMethodRunDirectory* methodRuns;
};
extern const Dn2CppMetadataImage dn2cpp_metadata_image;
extern const void* const dn2cpp_metadata_blocks[];
extern const std::size_t dn2cpp_metadata_block_count;

enum class Dn2CppMetadataKind : unsigned char
{
    Type, Field, Method, Parameter, Property, Attribute, EnumMember, Event
};
template<class Row> struct Dn2CppMetadataTraits;
#define DN2CPP_METADATA_KIND(Row, Kind) \
    template<> struct Dn2CppMetadataTraits<Row> \
    { static constexpr auto kind = Dn2CppMetadataKind::Kind; }
DN2CPP_METADATA_KIND(Dn2CppTypeReflection, Type);
DN2CPP_METADATA_KIND(Dn2CppFieldInfo, Field);
DN2CPP_METADATA_KIND(Dn2CppMethodInfo, Method);
DN2CPP_METADATA_KIND(Dn2CppParamInfo, Parameter);
DN2CPP_METADATA_KIND(Dn2CppPropInfo, Property);
DN2CPP_METADATA_KIND(Dn2CppEventInfo, Event);
DN2CPP_METADATA_KIND(Dn2CppAttrInfo, Attribute);
DN2CPP_METADATA_KIND(Dn2CppEnumMember, EnumMember);
#undef DN2CPP_METADATA_KIND

// Static records are even-aligned; the stored pointer is one byte past their
// start. Native rows and dynamic method and constructor deltas keep untagged real
// addresses.
// Image records carry ULEB block id, padded length and presence mask index, followed by
// schema-ordered ULEBs: signed values use zigzag, references use one-based pool ids.
// A method mask with its upper word equal to 0x80000000 stores a run
// index in its low word. The row address determines its argument ordinal.
// Image string ids resolve through the image text table; adjacent blocks keep their local pointers.
// Block id UINT64_MAX instead carries a backward offset to an adjacent block
// and the mask bits themselves. Such records need no generated image tables.
// Packed views decode on the stack; native views borrow the row. Identity always
// belongs to the original handle.
void dn2cpp_metadata_decode(void* destination, Dn2CppMetadataKind kind, const void* handle);
const void* dn2cpp_metadata_at(const void* table, Dn2CppMetadataKind kind, std::size_t stride, std::size_t index);
// A zero scan stride marks packed records, whose lengths vary.
std::size_t dn2cpp_metadata_scan_stride(const void* table, Dn2CppMetadataKind kind, std::size_t nativeStride);
const void* dn2cpp_metadata_scan_next(const void* row, std::size_t stride);
bool dn2cpp_metadata_is_image_method(const void* handle);

inline bool dn2cpp_metadata_is_method_delta(const void* data)
{
    uintptr_t marker;
    std::memcpy(&marker, data, sizeof(marker));
    return marker == 1;
}

inline const void* dn2cpp_metadata_native(Dn2CppMetadataKind kind, const void* data)
{
    if (data == nullptr || (reinterpret_cast<uintptr_t>(data) & 1) != 0
        || (kind == Dn2CppMetadataKind::Method && dn2cpp_metadata_is_method_delta(data)))
        return nullptr;
    return data;
}

template<class Row> class Dn2CppMetadataHandle
{
    const void* data_ = nullptr;
    struct Raw {};
    constexpr Dn2CppMetadataHandle(Raw, const void* data) : data_(data) {}
    struct View
    {
        // Native reads never initialize an expanded row. Decoded views own their
        // row without storing its address, so copying a view cannot dangle.
        union { Row value; };
        const Row* native;
        explicit View(const void* data)
            : native(static_cast<const Row*>(dn2cpp_metadata_native(Dn2CppMetadataTraits<Row>::kind, data)))
        {
            static_assert(std::is_trivially_destructible<Row>::value, "must not require destruction");
            if (native == nullptr)
            {
                new (&value) Row;
                dn2cpp_metadata_decode(&value, Dn2CppMetadataTraits<Row>::kind, data);
            }
        }
        View(const View& other) : native(other.native)
        {
            if (native == nullptr)
                new (&value) Row(other.value);
        }
        View(View&& other) : View(other) {}
        ~View() {}
        const Row* operator->() const { return native != nullptr ? native : &value; }
    };
public:
    constexpr Dn2CppMetadataHandle() = default;
    constexpr Dn2CppMetadataHandle(const Row* data) : data_(data) {}
    static constexpr Dn2CppMetadataHandle from_static(const uint8_t* data)
    {
        return Dn2CppMetadataHandle(Raw{}, data + 1);
    }
    static constexpr Dn2CppMetadataHandle from_raw(const void* data)
    {
        return Dn2CppMetadataHandle(Raw{}, data);
    }
    constexpr const void* identity() const { return data_; }
    constexpr explicit operator bool() const { return data_ != nullptr; }
    const Row* native() const
    { return static_cast<const Row*>(dn2cpp_metadata_native(Dn2CppMetadataTraits<Row>::kind, data_)); }
    View operator->() const { return View(data_); }
    Row operator*() const { return *View(data_).operator->(); }
    friend constexpr bool operator==(Dn2CppMetadataHandle a, Dn2CppMetadataHandle b)
    { return a.data_ == b.data_; }
    friend constexpr bool operator!=(Dn2CppMetadataHandle a, Dn2CppMetadataHandle b)
    { return a.data_ != b.data_; }
};

template<class Row> class Dn2CppMetadataTable
{
    const void* data_ = nullptr;
    struct Raw {};
    constexpr Dn2CppMetadataTable(Raw, const void* data) : data_(data) {}
public:
    constexpr Dn2CppMetadataTable() = default;
    constexpr Dn2CppMetadataTable(const Row* data) : data_(data) {}
    static constexpr Dn2CppMetadataTable from_static(const uint8_t* data)
    {
        return Dn2CppMetadataTable(Raw{}, data + 1);
    }
    static constexpr Dn2CppMetadataTable from_raw(const void* data)
    {
        return Dn2CppMetadataTable(Raw{}, data);
    }
    constexpr const void* identity() const { return data_; }
    constexpr explicit operator bool() const { return data_ != nullptr; }
    Dn2CppMetadataHandle<Row> operator[](std::size_t index) const
    {
        return Dn2CppMetadataHandle<Row>::from_raw(dn2cpp_metadata_at(data_, Dn2CppMetadataTraits<Row>::kind, sizeof(Row), index));
    }
    class Cursor
    {
        friend class Dn2CppMetadataTable;
        const void* row_;
        std::size_t stride_;
        int32_t remaining_;

        Cursor(const void* first, int32_t count)
            : row_(first), stride_(count > 1
                ? dn2cpp_metadata_scan_stride(first, Dn2CppMetadataTraits<Row>::kind, sizeof(Row))
                : 0), remaining_(count) {}
    public:
        explicit operator bool() const { return remaining_ > 0; }
        constexpr Dn2CppMetadataHandle<Row> operator*() const
        { return Dn2CppMetadataHandle<Row>::from_raw(row_); }
        void operator++()
        {
            if (--remaining_ > 0)
                row_ = dn2cpp_metadata_scan_next(row_, stride_);
        }
    };

    Cursor scan(int32_t count) const { return Cursor(data_, count); }

    friend constexpr bool operator==(Dn2CppMetadataTable a, Dn2CppMetadataTable b)
    { return a.data_ == b.data_; }
    friend constexpr bool operator!=(Dn2CppMetadataTable a, Dn2CppMetadataTable b)
    { return a.data_ != b.data_; }
};

static_assert(sizeof(Dn2CppMetadataHandle<Dn2CppMethodInfo>) == sizeof(void*), "invalid metadata representation");
static_assert(sizeof(Dn2CppMetadataTable<Dn2CppMethodInfo>) == sizeof(void*), "invalid metadata representation");
static_assert(Dn2CppIsTriviallyCopyable<Dn2CppMetadataHandle<Dn2CppMethodInfo>>::value, "must be trivially copyable");
static_assert(Dn2CppIsTriviallyCopyable<Dn2CppMetadataTable<Dn2CppMethodInfo>>::value, "must be trivially copyable");

// MSVC can emit a function to construct every row in a large table when
// method addresses and converting constructors occur in the same initializer.
// Store these three nested handles as one-word aggregates. Native and packed
// addresses use the same tag and the usual typed table API at the use site.
template<class Row>
struct Dn2CppMethodTableRef
{
    const void* data;

    constexpr Dn2CppMetadataTable<Row> view() const { return Dn2CppMetadataTable<Row>::from_raw(data); }
    constexpr operator Dn2CppMetadataTable<Row>() const { return view(); }
    constexpr explicit operator bool() const { return data != nullptr; }
    constexpr bool operator==(std::nullptr_t) const { return data == nullptr; }
    constexpr bool operator!=(std::nullptr_t) const { return data != nullptr; }
    constexpr const void* identity() const { return data; }
    Dn2CppMetadataHandle<Row> operator[](std::size_t index) const { return view()[index]; }
    typename Dn2CppMetadataTable<Row>::Cursor scan(int32_t count) const { return view().scan(count); }

    Dn2CppMethodTableRef& operator=(Dn2CppMetadataTable<Row> table)
    {
        data = table.identity();
        return *this;
    }
};

static_assert(sizeof(Dn2CppMethodTableRef<Dn2CppParamInfo>) == sizeof(void*), "unexpected method table stride");
static_assert(std::is_trivial<Dn2CppMethodTableRef<Dn2CppParamInfo>>::value, "expected a plain metadata address");
static_assert(sizeof(Dn2CppMethodTableRef<Dn2CppAttrInfo>) == sizeof(void*), "unexpected method attribute stride");
static_assert(alignof(Dn2CppMethodTableRef<Dn2CppParamInfo>) == alignof(void*), "unexpected parameter alignment");
static_assert(alignof(Dn2CppMethodTableRef<Dn2CppAttrInfo>) == alignof(void*), "unexpected attribute alignment");
static_assert(std::is_standard_layout<Dn2CppMethodTableRef<Dn2CppParamInfo>>::value &&
    std::is_standard_layout<Dn2CppMethodTableRef<Dn2CppAttrInfo>>::value &&
    std::is_trivial<Dn2CppMethodTableRef<Dn2CppAttrInfo>>::value, "expected plain nested metadata addresses");
