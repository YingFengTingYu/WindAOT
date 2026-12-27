// Standalone native PAL probe. Build as a one-TU app with DN2CPP_PCH=OFF.
// With --stdin, read one UTF-8 culture name per line for an external oracle.
#include "dn2cpp_core.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

// As in samples/native/gcbarrier, the executable has no managed image.
// Its metadata tables are empty and the two managed field hooks must
// never run in this native-only probe.
const void* const dn2cpp_metadata_blocks[] = { nullptr };
const Dn2CppMetadataImage dn2cpp_metadata_image{};
const std::size_t dn2cpp_metadata_block_count = 0;
const Dn2CppTypeRegEntry dn2cpp_type_registry[] = { {} };
const Dn2CppTypeRegistryInfo dn2cpp_type_registry_info{};
const Dn2CppTypeBind dn2cpp_type_binds[] = { {} };
const int32_t dn2cpp_type_bind_count = 0;
const Dn2CppAssemblyRegEntry dn2cpp_assembly_registry[] = { {} };
const int32_t dn2cpp_assembly_registry_count = 0;
const Dn2CppDelegateReflEntry dn2cpp_delegate_refl_registry[] = { {} };
const int32_t dn2cpp_delegate_refl_registry_count = 0;
const Dn2CppGvmRowDispatch dn2cpp_gvm_row_dispatch[] = { {} };
const int32_t dn2cpp_gvm_row_dispatch_count = 0;
const Dn2CppVirtualMethodRange* const dn2cpp_virtual_method_ranges[] = { nullptr };
const int32_t dn2cpp_virtual_method_range_count = 0;
const Dn2CppVirtualMethodRow dn2cpp_virtual_method_rows[] = { {} };
const Dn2CppVirtualMethodDescription dn2cpp_virtual_method_descriptions[] = { {} };
const Dn2CppTypeInfo* const dn2cpp_virtual_method_owners[] = { nullptr };
const Dn2CppItfImplSlots dn2cpp_itf_impl_slots[] = { {} };
const int32_t dn2cpp_itf_impl_slot_count = 0;
const Dn2CppRenamedSlotBody dn2cpp_renamed_slot_bodies[] = { {} };
const int32_t dn2cpp_renamed_slot_body_count = 0;
const Dn2CppBclMessage dn2cpp_bcl_messages[] = { {} };
const int32_t dn2cpp_bcl_message_count = 0;
const int32_t dn2cpp_exception_get_message_slot = -1;
const Dn2CppRuntimeTemplate* const dn2cpp_runtime_templates = nullptr;
const int32_t dn2cpp_runtime_template_count = 0;
bool dn2cpp_argument_exception_store(Dn2CppObject*, Dn2CppString*, Dn2CppObject*) { std::abort(); }
bool dn2cpp_object_disposed_exception_store(Dn2CppObject*, Dn2CppString*) { std::abort(); }

static Dn2CppString* managed(const char* value)
{
    return dn2cpp_string_from_utf8(value, static_cast<int32_t>(std::strlen(value)));
}

static std::string utf8(Dn2CppString* value)
{
    const int32_t count = dn2cpp_string_to_utf8(value, nullptr, 0);
    std::string text(static_cast<size_t>(count), '\0');
    if (count)
        dn2cpp_string_to_utf8(value, &text[0], count);
    return text;
}

static void report(const char* name)
{
    auto* input = managed(name);
    const bool defined = dn2cpp_culture_is_predefined(input);
    const auto* c = dn2cpp_culture_new_name(input, true);
    const auto* plain = dn2cpp_culture_new_name(input, false);
    const auto* cached = dn2cpp_culture_by_name(input, true);
    auto* english = dn2cpp_culture_english_name(c);
    auto* parent = dn2cpp_culture_parent_name(c);
    std::printf("%s|%d|%s|%s|%d|%d|%d\n", name, defined, utf8(parent).c_str(), utf8(english).c_str(),
        dn2cpp_culture_use_user_override(c), dn2cpp_culture_use_user_override(plain),
        dn2cpp_culture_use_user_override(cached));
}

static bool slots()
{
    const auto* inv = dn2cpp_nfi_invariant();
    const auto* c = dn2cpp_culture_new_name(managed("fr-FR"), true);
    const auto* sameName = dn2cpp_culture_new_name(managed("fr-FR"), true);
    const auto* fresh = dn2cpp_nfi_unwrap(dn2cpp_nfi_clone(c, DN2CPP_NFI_KIND_CULTURE));
    auto** slot = dn2cpp_culture_parent_slot(c);
    auto** invariant = dn2cpp_culture_parent_slot(inv);
    if (!slot || *slot || !invariant || *invariant || slot == invariant ||
        slot == dn2cpp_culture_parent_slot(sameName) || slot == dn2cpp_culture_parent_slot(fresh))
        return false;
    auto* parent = dn2cpp_nfi_wrap(dn2cpp_culture_new_name(dn2cpp_culture_parent_name(c), true),
        DN2CPP_NFI_KIND_CULTURE);
    if (dn2cpp_interlocked_cmpxchg_ref(slot, parent, nullptr) != nullptr)
        return false;
    const auto* copy = dn2cpp_nfi_unwrap(dn2cpp_nfi_clone(c, DN2CPP_NFI_KIND_CULTURE));
    const auto* readOnly = dn2cpp_culture_read_only(c);
    dn2cpp_gc_collect();
    auto* invBox = dn2cpp_nfi_wrap(inv, DN2CPP_NFI_KIND_CULTURE);
    return dn2cpp_interlocked_cmpxchg_ref(slot, invBox, nullptr) == parent
        && dn2cpp_interlocked_cmpxchg_ref(invariant, invBox, nullptr) == nullptr
        && *slot == parent && *invariant == invBox
        && *dn2cpp_culture_parent_slot(sameName) == nullptr && *dn2cpp_culture_parent_slot(fresh) == nullptr
        && slot != dn2cpp_culture_parent_slot(copy) && slot != dn2cpp_culture_parent_slot(readOnly)
        && *dn2cpp_culture_parent_slot(copy) == parent && *dn2cpp_culture_parent_slot(readOnly) == parent
        && dn2cpp_culture_use_user_override(copy) && dn2cpp_culture_use_user_override(readOnly)
        && !dn2cpp_culture_use_user_override(inv)
        && dn2cpp_culture_use_user_override(dn2cpp_culture_new_lcid(1033, true))
        && !dn2cpp_culture_use_user_override(dn2cpp_culture_new_lcid(1033, false))
        && !dn2cpp_culture_use_user_override(dn2cpp_culture_new_lcid(127, true))
        && dn2cpp_culture_english_name(c) == dn2cpp_culture_english_name(copy)
        && dn2cpp_culture_english_name(c) == dn2cpp_culture_english_name(readOnly);
}

static bool pair(const char* name, const char* altName)
{
    auto* primary = managed(name);
    auto* alternate = managed(altName);
    const auto* writable = dn2cpp_culture_new_name(alternate, true);
    auto* untouched = dn2cpp_culture_text_info(writable);
    const auto* c = dn2cpp_culture_new_alt(primary, alternate);
    const auto* again = dn2cpp_culture_new_alt(primary, alternate);
    const auto* base = dn2cpp_culture_by_name(primary, true);
    const auto* source = dn2cpp_culture_by_name(alternate, true);
    auto* text = dn2cpp_culture_text_info(c);
    auto* wrapper = dn2cpp_nfi_wrap(c, DN2CPP_NFI_KIND_CULTURE);
    auto* other = dn2cpp_nfi_wrap(again, DN2CPP_NFI_KIND_CULTURE);
    const auto* copy = dn2cpp_nfi_unwrap(dn2cpp_nfi_clone(c, DN2CPP_NFI_KIND_CULTURE));
    const auto* readOnly = dn2cpp_culture_read_only(copy);
    const auto* plain = dn2cpp_culture_new_name(alternate, false);
    dn2cpp_gc_collect();
    // The generated factory creates CompareInfo. Native code can verify
    // its source and publication slot without fabricating a managed object.
    auto** shared = dn2cpp_culture_compare_slot(source);
    if (c == again || c == base || c == source || !c->isReadOnly || dn2cpp_culture_use_user_override(c)
        || !text->isReadOnly || text != dn2cpp_culture_text_info(source) || text != dn2cpp_culture_text_info(again)
        || untouched == text || untouched->isReadOnly || dn2cpp_culture_text_info(writable) != untouched
        || dn2cpp_culture_compare_source(c) != source || shared != dn2cpp_culture_compare_slot(c)
        || shared != dn2cpp_culture_compare_slot(again) || shared != dn2cpp_culture_compare_slot(copy)
        || shared != dn2cpp_culture_compare_slot(readOnly) || shared == dn2cpp_culture_compare_slot(plain)
        || (shared == dn2cpp_culture_compare_slot(writable)) != dn2cpp_culture_use_user_override(writable)
        || !dn2cpp_string_equals(text->name, dn2cpp_culture_sort_name(source))
        || dn2cpp_culture_compare_source(copy) != source || dn2cpp_culture_text_info(copy) == text
        || dn2cpp_culture_text_info(copy)->isReadOnly || copy->isReadOnly
        || !dn2cpp_object_equals(wrapper, other)
        || dn2cpp_object_gethashcode(wrapper) != dn2cpp_object_gethashcode(other))
        return false;
    auto* number = dn2cpp_culture_number_format(c);
    const bool equal = dn2cpp_object_equals(wrapper, dn2cpp_nfi_wrap(base, DN2CPP_NFI_KIND_CULTURE)) != 0;
    std::printf("%s|%s|%s|%s|%s|%s|%s|%s|%d\n", name, altName,
        utf8(dn2cpp_culture_name(c)).c_str(), utf8(dn2cpp_culture_tostring(c)).c_str(),
        utf8(dn2cpp_culture_english_name(c)).c_str(), utf8(text->name).c_str(),
        utf8(dn2cpp_culture_tostring(dn2cpp_culture_compare_source(c))).c_str(),
        utf8(dn2cpp_format_r8_c(1234.5, managed("N1"), number)).c_str(), equal);
    return number->isReadOnly != 0 && number != dn2cpp_culture_number_format(base);
}

static bool pairs()
{
    auto** cache = dn2cpp_culture_pair_cache_slot();
    if (cache == nullptr || *cache != nullptr)
        return false;
    const char* names[][2] = {{"fr-FR", "en-US"}, {"fr-FR", "tr-TR"}, {"fr-FR", "de-DE_phoneb"},
        {"de-DE", "fr-FR"}, {"en-US", "en-US"}, {"", "en-US"}, {"fr-FR", ""}, {"zh-CN", "zh-CHS"},
        {"zh-TW", "zh-CHT"}, {"es-ES", "ja-JP"}, {"de-DE_phoneb", "de-DE"}, {"fr-FR", "fr-FR"}};
    for (const auto& nameset : names)
        if (!pair(nameset[0], nameset[1]))
        {
            std::fprintf(stderr, "pair mismatch %s/%s\n", nameset[0], nameset[1]);
            return false;
        }
    return cache == dn2cpp_culture_pair_cache_slot() && *cache == nullptr;
}

int main(int argc, char** argv)
{
    Dn2CppTaskEntryScope entry;
    dn2cpp_runtime_init();
    int rc = 0;
    try
    {
        if (argc == 2 && std::strcmp(argv[1], "--pairs") == 0)
            rc = pairs() ? 0 : 4;
        else if (argc == 2 && std::strcmp(argv[1], "--stdin") == 0)
        {
            char name[512];
            while (std::fgets(name, sizeof(name), stdin))
            {
                name[std::strcspn(name, "\r\n")] = '\0';
                try { report(name); }
                catch (Dn2CppException&) { std::printf("%s|exception\n", name); rc = 2; }
            }
        }
        else
        {
            const char* names[] = {"", "C", "en", "en-US", "fr-FR", "fr-Latn-FR", "zz-ZZ", "en-XY",
                "zh-CN", "zh-TW", "zh-CHS", "zh-CHT", "zh-Hans-CN", "sr-Cyrl-RS", "de-DE_phoneb",
                "en-US_POSIX", "en-US-u-nu-arab", "en-US-x-custom", "de-DE-u-co-phonebk"};
            for (const char* name : names)
                report(name);
            if (!slots() || dn2cpp_culture_is_predefined(managed("en/US"))
                || dn2cpp_culture_is_predefined(managed("\xc3\xa9"))
                || dn2cpp_culture_is_predefined(managed("abcdefghijkl-US")))
                rc = 3;
        }
    }
    catch (Dn2CppException& ex)
    {
        dn2cpp_report_unhandled_exception(ex.obj);
        rc = 1;
    }
    dn2cpp_main_exit(rc);
    return rc;
}
