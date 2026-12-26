using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal TypeReference? Replacement(TypeReference type)
    {
        if (!type.Framework()) return null;
        if (!Windows && type.FullName == "System.Text.Encoding") return Support.GetType("WindAOT.Managed.PortableEncoding");
        if (Windows && !type.IsArray && !type.IsPointer && !type.IsByReference &&
            BackendTypes.Names.TryGetValue(type.GetElementType().FullName, out var managed))
        {
            var bare = Support.GetType(managed) ?? throw new Diagnostic($"Cannot locate managed implementation {managed}.");
            if (type is not GenericInstanceType instance) return bare;
            var mapped = new GenericInstanceType(bare);
            foreach (var arg in instance.GenericArguments) mapped.GenericArguments.Add(arg);
            return mapped;
        }
        if (Windows && type.FullName == "System.IO.FileStream") return Support.GetType("WindAOT.Managed.DiskStream");
        if (Windows && type.FullName == "System.IO.StreamReader") return Support.GetType("WindAOT.Managed.Lines");
        if (type.FullName == "System.Numerics.Matrix3x2") return Support.GetType("WindAOT.Managed.Matrix");
        if (type.FullName is "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4")
            return Support.GetType("WindAOT.Managed.Vec" + type.Name[^1]);
        if (type is not GenericInstanceType generic) return null;
        if (Windows && FrameworkIL(type)) return null;
        string? name = generic.ElementType.FullName switch
        {
            "System.Nullable`1" => "WindAOT.Managed.Optional`1",
            "System.Collections.Generic.Dictionary`2" => "WindAOT.Managed.Map`2",
            "System.Collections.Generic.Dictionary`2/Enumerator" => "WindAOT.Managed.Map`2/Enumerator",
            "System.Collections.Generic.KeyValuePair`2" => "WindAOT.Managed.Pair`2",
            _ => null
        };
        if (name == null) return null;
        var replacement = new GenericInstanceType(Support.GetType(name) ?? throw new Diagnostic($"Missing implementation {name}."));
        foreach (var arg in generic.GenericArguments) replacement.GenericArguments.Add(arg);
        return replacement;
    }

    internal MethodDefinition ReplacementMethod(TypeReference type, string name, TypeReference[] parameters, TypeReference result, params TypeReference[] genericArguments)
    {
        var binding = new Binding(type, genericArguments);
        var match = type.Definition().Methods.SingleOrDefault(m => m.Name == name &&
            m.GenericParameters.Count == genericArguments.Length &&
            (name is not ("op_Explicit" or "op_Implicit") || binding.Bind(m.ReturnType).Key() == result.Key()) && m.Parameters.Count == parameters.Length &&
            m.Parameters.Select(p => binding.Bind(p.ParameterType).Key()).SequenceEqual(parameters.Select(t => t.Key())));
        if (match != null) return match;
        string owner = BackendTypes.Originals.ContainsKey(type.GetElementType().FullName) ? type.Key() : type.FullName;
        throw new Diagnostic($"Unsupported method '{owner}::{name}({string.Join(",", parameters.Select(t => t.FullName))})'.");
    }
}

internal sealed partial class MethodEmitter
{
    private bool KeyIntrinsic(MethodDefinition method, TypeReference type, Value[] args)
    {
        if (method.Module != c.Support || method.Name is not ("KeyHash" or "SameKey")) return false;
        var key = ((GenericInstanceType)type).GenericArguments[0];
        string x = args[0].Name;
        string ignore = args[^1].Type.MetadataType == MetadataType.Boolean ? args[^1].Name : "false";
        if (method.Name == "SameKey")
            Push(Core.Boolean, c.ValueOp("eq", key, x, args[1].Name, ignore));
        else
        {
            if (c.Category(key) == Kind.Reference) Guard($"!{x}", "ArgumentNullException");
            Push(Core.UInt32, c.ValueOp("hash", key, x, ignore: ignore));
        }
        Check();
        return true;
    }
}
