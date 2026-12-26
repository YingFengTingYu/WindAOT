using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal bool ArrayBoxing { get; set; }
    internal bool ArrayElementTypes { get; set; }
    private readonly List<(Layout Array, Layout Value, int PayloadOffset)> arrayBoxes = [];

    // Both Array.GetValue and IEnumerator.Current box a copy of the element.
    // Nullable<T> instead boxes the payload, or produces a null reference.
    private (Layout Value, int Offset) BoxedLayout(TypeReference type)
    {
        if (type is GenericInstanceType g && g.ElementType.FullName == "System.Nullable`1")
            return (Describe(g.GenericArguments[0]), Describe(type).Fields["value"].Offset);
        return (Describe(type), 0);
    }

    private void PrepareArrayMetadata()
    {
        // GetElementType needs actual type objects, including the intermediate
        // array types of a jagged array. Prepare them before assigning table ids.
        if (ArrayElementTypes)
            foreach (var layout in layouts.Values.ToArray())
                for (var t = layout.Type; t is ArrayType a && !a.ElementType.IsPointer; t = a.ElementType)
                    Describe(a.ElementType);
        if (!ArrayBoxing) return;
        foreach (var layout in layouts.Values.ToArray())
        {
            if (layout.Type is not ArrayType array || array.ElementType.IsPointer ||
                Category(array.ElementType) == Kind.Reference) continue;
            var (value, offset) = BoxedLayout(array.ElementType);
            arrayBoxes.Add((layout, value, offset));
        }
    }

    private void WriteArrayBoxes(StringBuilder sb)
    {
        sb.AppendLine("""
            WA_API Ref array_box(Ref array, uint32_t index) {
                const TypeRow& row = type_row(array->type);
                const byte* item = data(array) + size_t(index) * row.stride;
                if (row.element != 0) return load<Ref>(item);
                uint32_t box = 0, width = 0, offset = 0;
                switch (array->type) {
            """);
        foreach (var (array, value, offset) in arrayBoxes)
            sb.AppendLine($"        case {array.Name}: box = {value.Name}; width = {value.Size}u; offset = {offset}u; break;");
        sb.AppendLine("""
                    default: raise(E_NotSupportedException); return nullptr;
                }
                if (offset && !*item) return nullptr;
                Ref copy = allocate(box, width);
                if (copy) std::memcpy(data(copy), item + offset, width);
                return copy;
            }
            """);
    }
}
