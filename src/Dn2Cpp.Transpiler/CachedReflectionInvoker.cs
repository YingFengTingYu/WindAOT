namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    internal static bool IsCachedReflectionInvoker(MethodInfo method)
    {
        var owner = method.DeclaringClass;
        if (owner.FullName is not ("System.Reflection.MethodInvoker" or "System.Reflection.ConstructorInvoker")
            || owner.Module != method.Module || owner.Module.AssemblyName != "System.Private.CoreLib"
            || !method.IsPublic || method.IsVirtual || method.IsSynthetic || method.Handle.IsNil
            || method.PInvoke is not null || method.Rva == 0 || method.Signature.GenericParameterCount != 0
            || method.Signature.Header.RawValue != (method.IsStatic ? 0 : 0x20))
            return false;
        bool ctor = owner.FullName == "System.Reflection.ConstructorInvoker";
        var parameters = method.Signature.ParameterTypes;
        if (method.IsStatic)
            return method.Name == "Create" && method.Signature.ReturnType.Class == owner
                && parameters is [{ Class: { } member }] && member.Module == owner.Module
                && member.FullName == (ctor ? "System.Reflection.ConstructorInfo" : "System.Reflection.MethodBase");
        if (method.Name != "Invoke" || !method.Signature.ReturnType.IsObject)
            return false;
        int first = ctor ? 0 : 1;
        if (!ctor && (parameters.Length == 0 || !parameters[0].IsObject))
            return false;
        if (parameters.Length == first + 1 && parameters[first].Class is { } span
            && span.Context.TypeArgs is [{ IsObject: true }] && span.Module == owner.Module && !span.Handle.IsNil)
        {
            var reader = owner.Module.Reader;
            var def = reader.GetTypeDefinition(span.Handle);
            return reader.StringComparer.Equals(def.Namespace, "System")
                && reader.StringComparer.Equals(def.Name, "Span`1");
        }
        if (parameters.Length > first + 4) return false;
        for (int i = first; i < parameters.Length; i++)
            if (!parameters[i].IsObject) return false;
        return true;
    }
}

internal sealed partial class Compilation
{
    internal void ReachCachedInvoker(ClassInfo owner, bool allocating)
    {
        NoteForceEmit(owner);
        if (!allocating) return;
        ReachAllocatedType(owner);
        DrainIfIdle();
    }
}

internal sealed partial class MethodCompiler
{
    private void EmitCachedReflectionInvoker(MethodInfo callee)
    {
        var owner = callee.DeclaringClass.EnsureMembers();
        bool ctor = owner.FullName == "System.Reflection.ConstructorInvoker";
        var field = owner.Fields.SingleOrDefault(f => !f.IsStatic && f.Name == "_method");
        if (field?.Type.Class is not { } declared || declared.Module != owner.Module || declared.FullName !=
            (ctor ? "System.Reflection.RuntimeConstructorInfo" : "System.Reflection.MethodBase"))
            throw new NotSupportedException($"{owner.FullName} has no compatible method field.");
        string wrapper = owner.CppStructName;
        Comp.ReachCachedInvoker(owner, callee.IsStatic);
        if (callee.IsStatic)
        {
            // CoreCLR's private call stubs are not valid here. Keep the real
            // managed wrapper and store its checked in-image member instead.
            var method = Pop();
            string member = NewTemp("Dn2CppObject*");
            string parameter = ctor ? "constructor" : "method";
            Emit($"{member} = {Cast(method, "Dn2CppObject*")};");
            Emit($"if (!{member}) dn2cpp_throw_argument_null_param(\"{parameter}\");");
            string invalid = $"{member}->type != &dn2cpp_runtimeconstructorinfo_type";
            if (!ctor) invalid += $" && {member}->type != &dn2cpp_methodinfo_type";
            Emit($"if ({invalid}) dn2cpp_throw_argument_text(&dn2cpp_argument_exception_type, \"An in-image runtime member is required.\", \"{parameter}\");");
            string obj = NewTemp(wrapper + "*");
            Emit($"{obj} = ({wrapper}*)dn2cpp_alloc(sizeof({wrapper}));");
            Emit($"((Dn2CppObject*){obj})->type = &{owner.CppTypeInfoName};");
            Emit($"dn2cpp_gc_store_ref(&{obj}->{field.CppName}, ({CppTypes.FieldOf(field)}){member});");
            Push(StackKind.Ref, wrapper + "*", obj);
            return;
        }

        int first = ctor ? 0 : 1;
        var parameters = callee.Signature.ParameterTypes;
        bool span = parameters.Length == first + 1 && !parameters[first].IsObject;
        string buffer, length;
        if (span)
        {
            string value = PopSpanTemp(parameters[first]);
            buffer = $"(Dn2CppObject**){value}.f__reference";
            length = $"{value}.f__length";
        }
        else
        {
            int count = parameters.Length - first;
            length = count.ToString();
            buffer = count == 0 ? "nullptr" : NewLocalArray("Dn2CppObject*", count);
            for (int i = count - 1; i >= 0; i--)
                Emit($"{buffer}[{i}] = {Cast(Pop(), "Dn2CppObject*")};");
        }
        string receiver = ctor ? "nullptr" : Cast(Pop(), "Dn2CppObject*");
        var self = Pop();
        string info = $"(Dn2CppMethodRef*)dn2cpp_null_check(({wrapper}*)({self.Expr}))->{field.CppName}";
        EmitCallResult(callee,
            $"dn2cpp_cached_reflection_invoke({info}, {receiver}, {buffer}, {length}, {(ctor ? "true" : "false")})");
    }
}
