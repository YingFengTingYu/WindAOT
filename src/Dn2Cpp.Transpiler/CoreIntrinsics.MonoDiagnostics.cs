using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // Match the two private FCalls, never the public wrappers. In particular
    // Mono's GetGCMemoryInfo(GCKind) must retain its platform exception.
    internal static bool IsMonoDiagnosticsLeaf(MethodInfo method)
    {
        if (method.Name is not ("_GetGCMemoryInfo" or "IsAttached_internal")
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.DeclaringClass.Module != method.Module
            || method.Module.Index == 0 || !method.Module.Owner.TargetsAndroid
            || method.Handle.IsNil || method.Rva != 0 || method.PInvoke is not null
            || method.ImplAttributes != MethodImplAttributes.InternalCall
            || method.Attributes != (MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig))
            return false;
        var reader = method.Module.Reader;
        if (reader.GetAssemblyDefinition().Version.Major != 11)
            return false;
        var def = reader.GetMethodDefinition(method.Handle);
        var blob = reader.GetBlobReader(def.Signature);
        if (method.Name == "IsAttached_internal")
            return method.DeclaringClass.FullName == "System.Diagnostics.Debugger"
                && blob.RemainingBytes == 3 && blob.ReadByte() == 0 && blob.ReadByte() == 0
                && blob.ReadByte() == (byte)SignatureTypeCode.Boolean;

        // static void (out long, out long, out long, out long, out long, out long)
        if (method.DeclaringClass.FullName != "System.GC" || blob.RemainingBytes != 15
            || blob.ReadByte() != 0 || blob.ReadByte() != 6 || blob.ReadByte() != (byte)SignatureTypeCode.Void)
            return false;
        int count = 0;
        foreach (var handle in def.GetParameters())
        {
            var parameter = reader.GetParameter(handle);
            if (parameter.SequenceNumber == 0) continue;
            if (++count > 6 || parameter.SequenceNumber != count || parameter.Attributes != ParameterAttributes.Out
                || blob.ReadByte() != (byte)SignatureTypeCode.ByReference
                || blob.ReadByte() != (byte)SignatureTypeCode.Int64)
                return false;
        }
        return count == 6;
    }
}
