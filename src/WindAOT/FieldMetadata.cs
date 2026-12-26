using System.Text;
using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    // Optional metadata for Type.GetField on application instance fields. Only
    // layouts already closed by the call graph participate. No assembly loading.
    private sealed record InstanceField(Layout Owner, string Name, int Flags, int Offset, int Box, int Width, int ReferenceType, int PayloadOffset, int PayloadWidth);
    private readonly List<InstanceField> reflectedFields = [];
    internal bool FieldWrites { get; set; }
    internal bool FieldsUsed { get; set; }

    private void PrepareFieldMetadata()
    {
        if (!FieldsUsed) return;
        foreach (var owner in layouts.Values.ToArray())
        {
            if (owner.Fields.Count == 0 || owner.Type.Framework() || owner.Type.IsArray) continue;
            var def = owner.Type.Definition();
            if (def.Module == Support) continue;
            foreach (var field in def.Fields.Where(f => !f.IsStatic))
            {
                if (!owner.Fields.TryGetValue(field.Name, out var info)) continue;
                var type = info.Type;
                if (type.IsPointer || Category(type) is Kind.Address or Kind.Void) continue;
                bool reference = Category(type) == Kind.Reference;
                var (box, offset) = reference ? (null, 0) : BoxedLayout(type);
                int access = field.IsPublic ? 16 : 32;
                reflectedFields.Add(new(owner, field.Name, access | (field.IsPrivate ? 256 : 0), info.Offset, box?.Id ?? 0, SizeOf(type),
                    reference && FieldWrites ? Describe(type).Id : 0, offset, box?.Size ?? 0));
            }
        }
        Describe(SystemType("System.Reflection.TargetException"));
    }

    private void WriteFieldMetadata(StringBuilder sb)
    {
        string targetError = Describe(SystemType("System.Reflection.TargetException")).Name;
        sb.AppendLine("""
            struct InstanceField {
                const wchar_t* name;
                uint32_t owner, access, offset, box, width, ref_type, payload, size;
                Ref cache;
            };
            static InstanceField instance_fields[] = {
                {nullptr, 0, 0, 0, 0, 0, 0, 0, 0, nullptr},
            """);
        foreach (var f in reflectedFields)
            sb.AppendLine($"    {{{WideLiteral(f.Name)}, {f.Owner.Name}, {f.Flags}u, {f.Offset}u, {f.Box}u, {f.Width}u, {f.ReferenceType}u, {f.PayloadOffset}u, {f.PayloadWidth}u, nullptr}},");
        sb.AppendLine($$"""
            };
            static const uint32_t field_count = sizeof(instance_fields) / sizeof(instance_fields[0]);
            WA_API Ref find_instance_field(uint32_t type, Ref name, uint32_t flags, uint32_t field_type) {
                if (!name) { raise(E_ArgumentNullException); return nullptr; }
                if (!(flags & 4)) { raise(E_NotSupportedException); return nullptr; }
                const wchar_t* text = wptr(name);
                for (int inherited = 0; inherited <= ((flags & 2) ? 0 : 1); ++inherited) {
                    for (uint32_t i = 1; i < field_count; ++i) {
                        InstanceField& f = instance_fields[i];
                        if ((flags & f.access & 48) == 0) continue;
                        if (inherited == 0 ? type != f.owner :
                            type == f.owner || (f.access & 256) || !instance(type, f.owner)) continue;
                        if (name->length != std::wcslen(f.name)) continue;
                        if (CompareStringOrdinal(text, name->length, f.name, -1, (flags & 1) != 0) == CSTR_EQUAL)
                            return shared_instance(f.cache, field_type, i);
                    }
                }
                return nullptr;
            }
            static const InstanceField* checked_field(Ref info, Ref target) {
                uint32_t id = info->length;
                if (id == 0 || id >= field_count) { raise(E_ArgumentException); return nullptr; }
                const InstanceField& f = instance_fields[id];
                if (!target || !instance(target->type, f.owner) || target->bytes < size_t(f.offset) + f.width) {
                    raise({{targetError}}); return nullptr;
                }
                return &f;
            }
            WA_API Ref field_value(Ref info, Ref target) {
                const InstanceField* f = checked_field(info, target);
                if (!f) return nullptr;
                const byte* source = data(target) + f->offset;
                if (!f->box) return load<Ref>(source);
                if (f->payload && !*source) return nullptr;
                Ref copy = allocate(f->box, f->size);
                if (copy) std::memcpy(data(copy), source + f->payload, f->size);
                return copy;
            }
            """);
        if (FieldWrites) sb.AppendLine("""
            WA_API void write_field(Ref info, Ref target, Ref value) {
                const InstanceField* f = checked_field(info, target);
                if (!f) return;
                byte* slot = data(target) + f->offset;
                if (!f->box) {
                    if (value && !instance(value->type, f->ref_type)) { raise(E_ArgumentException); return; }
                    store<Ref>(slot, value);
                } else if (value) {
                    if (value->type != f->box || value->bytes < f->size) { raise(E_ArgumentException); return; }
                    if (f->payload) *slot = 1;
                    std::memmove(slot + f->payload, data(value), f->size);
                } else {
                    std::memset(slot, 0, f->width);
                }
            }
            """);
    }
}
