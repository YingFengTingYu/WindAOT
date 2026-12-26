using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal enum Kind { Void, I4, I8, Native, F4, F8, Reference, Address, Value }

internal static class Meta
{
    internal static bool Framework(this TypeReference t)
    {
        var scope = t.GetElementType().Scope;
        string name = scope is ModuleDefinition m ? m.Assembly.Name.Name : scope.Name;
        if (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal))
        {
            var assembly = scope is ModuleDefinition module ? module.Assembly.Name : scope as AssemblyNameReference;
            if (assembly?.PublicKeyToken is { Length: 8 }) return true;
        }
        return name is "mscorlib" or "netstandard" or "System" or "System.Private.CoreLib"
            or "System.Runtime" or "System.Console" or "System.Collections" or "System.Linq"
            or "System.Runtime.Extensions" or "System.Memory" or "System.Numerics.Vectors" or "System.Runtime.CompilerServices.Unsafe"
            or "System.Threading" or "System.Threading.Thread" or "System.Runtime.InteropServices";
    }

    internal static string Key(this TypeReference t)
    {
        if (t is GenericInstanceType g)
            return g.ElementType.Key() + "<" + string.Join(",", g.GenericArguments.Select(Key)) + ">";
        if (t is ArrayType a) return a.ElementType.Key() + "[" + new string(',', a.Rank - 1) + "]";
        if (t is ByReferenceType b) return b.ElementType.Key() + "&";
        if (t is PointerType p) return p.ElementType.Key() + "*";
        var scope = t.Scope is ModuleDefinition m ? m.Assembly.Name.Name : t.Scope.Name;
        if (scope == "WindAOT")
        {
            if (BackendTypes.Originals.TryGetValue(t.FullName, out var original)) return original;
            switch (t.FullName)
            {
                case "WindAOT.Managed.DiskStream": return "System.IO.FileStream";
                case "WindAOT.Managed.Lines": return "System.IO.StreamReader";
                case "WindAOT.Managed.Matrix": return "System.Numerics.Matrix3x2";
                case "WindAOT.Managed.Vec2": return "System.Numerics.Vector2";
                case "WindAOT.Managed.Vec3": return "System.Numerics.Vector3";
                case "WindAOT.Managed.Vec4": return "System.Numerics.Vector4";
                case "WindAOT.Managed.Optional`1": return "System.Nullable`1";
                case "WindAOT.Managed.Map`2": return "System.Collections.Generic.Dictionary`2";
                case "WindAOT.Managed.Map`2/Enumerator": return "System.Collections.Generic.Dictionary`2/Enumerator";
                case "WindAOT.Managed.Pair`2": return "System.Collections.Generic.KeyValuePair`2";
            }
        }
        return (t.Framework() ? "" : scope + ":") + t.FullName;
    }

    internal static string Identifier(string name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name)
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch == '_' ? ch : '_');
        return sb.ToString();
    }

    // User symbols are always prefixed by a unique number. Avoid C++ reserved
    // double underscores in compiler-generated .NET names such as <>c__DisplayClass.
    internal static string SymbolPart(string name)
    {
        string stem = Identifier(name).Trim('_');
        while (stem.Contains("__", StringComparison.Ordinal)) stem = stem.Replace("__", "_");
        return stem.Length > 0 ? stem : "generated";
    }

    internal static TypeReference Strip(TypeReference t) => t switch
    {
        PinnedType p => Strip(p.ElementType),
        OptionalModifierType o => Strip(o.ElementType),
        RequiredModifierType r => Strip(r.ElementType),
        _ => t
    };

    internal static TypeDefinition Definition(this TypeReference t) =>
        t.Resolve() ?? throw new Diagnostic($"Could not resolve type '{t.FullName}'. Supply -r <directory>.");

    internal static MethodDefinition Definition(this MethodReference method) =>
        method.Resolve() ?? throw new Diagnostic($"Could not resolve method '{method.FullName}'.");

    internal static bool List(TypeReference t) => t is GenericInstanceType g &&
        g.ElementType.FullName == "System.Collections.Generic.List`1";

    internal static bool ListIterator(TypeReference t) => t is GenericInstanceType g &&
        g.ElementType.FullName == "System.Collections.Generic.List`1/Enumerator";

    internal static bool Span(TypeReference t) => t is GenericInstanceType span &&
        span.ElementType.FullName is "System.Span`1" or "System.ReadOnlySpan`1";

    internal static bool Delegate(TypeReference t) =>
        !t.IsArray && !t.IsPointer && !t.IsByReference && t.Definition().BaseType?.FullName == "System.MulticastDelegate";
}

/// <summary>Closed generic environment for one specialized method or type.</summary>
internal sealed record Binding(TypeReference Owner, TypeReference[] MethodArgs)
{
    internal Binding(TypeReference owner) : this(owner, []) { }

    internal TypeReference Bind(TypeReference t)
    {
        t = Meta.Strip(t);
        switch (t)
        {
            case GenericParameter p:
                if (p.Type == GenericParameterType.Method && p.Position < MethodArgs.Length)
                    return MethodArgs[p.Position];
                if (p.Type == GenericParameterType.Type && Owner is GenericInstanceType g &&
                    p.Position < g.GenericArguments.Count)
                    return g.GenericArguments[p.Position];
                throw new Diagnostic($"Open generic parameter '{p}' in {Owner.FullName}.");
            case GenericInstanceType instance:
                var closed = new GenericInstanceType(instance.ElementType);
                foreach (var a in instance.GenericArguments) closed.GenericArguments.Add(Bind(a));
                return closed;
            case ArrayType a when a.IsVector: return new ArrayType(Bind(a.ElementType));
            case ArrayType a: return new ArrayType(Bind(a.ElementType), a.Rank);
            case ByReferenceType b: return new ByReferenceType(Bind(b.ElementType));
            case PointerType p: return new PointerType(Bind(p.ElementType));
            case FunctionPointerType f: return f.Module?.TypeSystem.IntPtr ?? Owner.Module.TypeSystem.IntPtr;
            default: return t;
        }
    }

    internal Binding For(MethodReference call)
    {
        var args = call is GenericInstanceMethod g ? g.GenericArguments.Select(Bind).ToArray() : [];
        return new Binding(Bind(call.DeclaringType), args);
    }
}

internal sealed record MethodPlan(MethodDefinition Definition, Binding Context, int Id, string Name)
{
    internal string Display => $"{Context.Owner.FullName}::{Definition.Name}" +
        (Context.MethodArgs.Length == 0 ? "" : "<" + string.Join(",", Context.MethodArgs.Select(t => t.FullName)) + ">") +
        "(" + string.Join(",", Definition.Parameters.Select(p => Context.Bind(p.ParameterType).FullName)) + ")";
    internal TypeReference Result => Context.Bind(Definition.ReturnType);
    internal TypeReference[] Arguments
    {
        get
        {
            List<TypeReference> types = [];
            if (Definition.HasThis)
                types.Add(Definition.DeclaringType.IsValueType ? new ByReferenceType(Context.Owner) : Context.Owner);
            types.AddRange(Definition.Parameters.Select(p => Context.Bind(p.ParameterType)));
            return types.ToArray();
        }
    }
}
