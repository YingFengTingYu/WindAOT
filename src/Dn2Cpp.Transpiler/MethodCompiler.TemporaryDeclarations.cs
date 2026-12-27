using System.Text;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // All scratch variables are hoisted before the body's first label. Keep their
    // assignments in place, including floating-point spills and GC-visible stores.
    // A bounded window avoids allocating a grouping table for each compiled method.
    private static void AppendTemporaryDeclarations(StringBuilder sb, List<(string Type, string Name)> declarations)
    {
        const int window = 64; // One bit per input. Keep output lines bounded separately.
        const int maxDeclarators = 32;
        for (int start = 0; start < declarations.Count;)
        {
            int end = start;
            while (end < declarations.Count && end - start < window && IsPlainTemporary(declarations[end]))
                end++;
            // An array, an object with a lifetime, or any unfamiliar declarator
            // stands alone. Never move another declaration across it.
            if (end == start)
                end++;

            ulong emitted = 0;
            for (int i = start; i < end; i++)
            {
                if ((emitted & (1UL << (i - start))) != 0)
                    continue;
                var (type, name) = declarations[i];
                sb.Append("    DN2CPP_MAYBE_UNUSED ").Append(type).Append(' ').Append(name);
                int star = type.IndexOf('*');
                int count = 1;
                for (int j = i + 1; j < end && count < maxDeclarators; j++)
                {
                    if (declarations[j].Type != type)
                        continue;
                    // In C++ each declarator owns its stars: T** a, **b.
                    sb.Append(", ");
                    if (star >= 0)
                        sb.Append('*', type.Length - star);
                    sb.Append(declarations[j].Name);
                    emitted |= 1UL << (j - start);
                    count++;
                }
                sb.AppendLine(";");
            }
            start = end;
        }
    }

    private static bool IsPlainTemporary((string Type, string Name) declaration)
    {
        var (type, name) = declaration;
        if (name.Length < 2 || name[0] != 't')
            return false;
        for (int i = 1; i < name.Length; i++)
            if (!char.IsAsciiDigit(name[i]))
                return false;

        int star = type.IndexOf('*');
        if (star < 0)
            return Scalar(type);
        for (int i = star + 1; i < type.Length; i++)
            if (type[i] != '*')
                return false;
        // A generated class name can be long. Validate it without copying it.
        if (type.StartsWith("t_", StringComparison.Ordinal) && star > 2)
        {
            for (int i = 2; i < star; i++)
                if (type[i] != '_' && !char.IsAsciiLetterOrDigit(type[i]))
                    return false;
            return true;
        }
        var element = type.AsSpan(0, star);
        // Only pointer declarators reach this list. In particular, a by-value
        // awaiter, builder or any other class still ends the current window.
        return element is "void" or "Dn2CppObject" or "Dn2CppString" or "Dn2CppType" or "Dn2CppTypeInfo"
            or "Dn2CppArray" or "Dn2CppArrayN" or "Dn2CppArrayRef" or "Dn2CppArrayI4"
            or "Dn2CppDelegate" or "Dn2CppTask" or "Dn2CppTaskAwaiter" or "Dn2CppConfiguredTaskAwaiter"
            or "Dn2CppAsyncBuilder" or "Dn2CppStringBuilder" or "Dn2CppISB" || Scalar(element);

        static bool Scalar(ReadOnlySpan<char> type) => type is "bool" or "char" or "char16_t" or "float" or "double"
            or "int8_t" or "uint8_t" or "int16_t" or "uint16_t" or "int32_t" or "uint32_t"
            or "int64_t" or "uint64_t" or "intptr_t" or "uintptr_t" or "size_t";
    }
}
