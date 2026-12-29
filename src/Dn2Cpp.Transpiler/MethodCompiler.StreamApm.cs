using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // CoreLib has many unrelated nested classes named <>c or *Promise. Match
    // the actual enclosing metadata type even for a closed generic instance.
    private static bool IsNestedCoreType(ClassInfo type, string ns, string owner, string name)
    {
        if (type.Module.AssemblyName != "System.Private.CoreLib" || type.Handle.IsNil)
            return false;
        var reader = type.Module.Reader;
        var nested = reader.GetTypeDefinition(type.Handle);
        var outer = nested.GetDeclaringType();
        if (outer.IsNil || !reader.StringComparer.Equals(nested.Name, name))
            return false;
        var parent = reader.GetTypeDefinition(outer);
        return parent.GetDeclaringType().IsNil && reader.StringComparer.Equals(parent.Namespace, ns)
            && reader.StringComparer.Equals(parent.Name, owner);
    }

    private static bool IsStreamTask(ClassInfo type) =>
        IsNestedCoreType(type, "System.IO", "Stream", "ReadWriteTask");

    internal static bool IsStreamTaskConstructor(MethodInfo m) =>
        m.Name == ".ctor" && m.DeclaringClass.Name == "ReadWriteTask"
        && !m.IsStatic && m.Rva != 0 && IsStreamTask(m.DeclaringClass);

    internal static bool IsStreamTaskWorker(MethodInfo m) =>
        (m.Name.StartsWith("<BeginReadInternal>", StringComparison.Ordinal)
            || m.Name.StartsWith("<BeginWriteInternal>", StringComparison.Ordinal))
        && IsNestedCoreType(m.DeclaringClass, "System.IO", "Stream", "<>c");

    internal static bool IsApmCompletion(MethodInfo m) =>
        IsTaskFactoryApmBody(m) || (m.Name == "Complete" && !m.IsStatic && m.Signature.ParameterTypes.Length == 4
            && IsNestedCoreType(m.DeclaringClass, "System.Threading.Tasks", "TaskFactory`1", "FromAsyncTrimPromise`1"));

    internal static bool IsStreamRuntimeBody(MethodInfo m)
    {
        if (m.Module.AssemblyName != "System.Private.CoreLib" || m.DeclaringClass.Module != m.Module
            || m.Handle.IsNil || m.PInvoke is not null || m.IsSynthetic
            || m.Name is not ("HasOverriddenBeginEndRead" or "HasOverriddenBeginEndWrite" or "RunReadWriteTask"))
            return false;
        // Mono implements these two private slot queries as internal calls.
        // They need the same Begin/End vtable comparison as CoreCLR's IL.
        if (m.Rva == 0 && (m.Name == "RunReadWriteTask" || !m.IsPrivate
            || m.ImplAttributes != System.Reflection.MethodImplAttributes.InternalCall))
            return false;
        var sig = m.Signature;
        if (sig.GenericParameterCount != 0)
            return false;
        return m.Name == "RunReadWriteTask"
            ? m.IsStatic && sig.ReturnType.IsVoid && sig.ParameterTypes is [{ Class: { } task }] && IsStreamTask(task)
            : !m.IsStatic && sig.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }
                && sig.ParameterTypes.Length == 0;
    }

    internal static (MethodInfo Begin, MethodInfo End) StreamApmSlots(MethodInfo method)
    {
        bool read = method.Name == "HasOverriddenBeginEndRead";
        var methods = method.DeclaringClass.EnsureMembers().Methods;
        MethodInfo Slot(string name, bool begin)
        {
            foreach (var m in methods)
            {
                if (m.Name != name || !m.IsVirtual || m.IsStatic || m.Handle.IsNil)
                    continue;
                var sig = m.Module.Reader.GetMethodDefinition(m.Handle).DecodeSignature(RawSignatureProvider.Instance, null);
                if (sig.GenericParameterCount == 0 && (begin
                    ? sig.ReturnType == "System.IAsyncResult" && sig.ParameterTypes is
                        ["System.Byte[]", "System.Int32", "System.Int32", "System.AsyncCallback", "System.Object"]
                    : sig.ReturnType == (read ? "System.Int32" : "System.Void") && sig.ParameterTypes is ["System.IAsyncResult"]))
                    return m;
            }
            throw new NotSupportedException($"Missing Stream.{name} virtual slot");
        }
        return (Slot(read ? "BeginRead" : "BeginWrite", true), Slot(read ? "EndRead" : "EndWrite", false));
    }

    internal static MethodInfo StreamCompletionMethod(ClassInfo task) =>
        task.EnsureMembers().Methods.FirstOrDefault(m =>
            m.Name == "System.Threading.Tasks.ITaskCompletionAction.Invoke" && !m.IsStatic
            && m.Signature.ParameterTypes is [{ Class.IntrinsicCppName: "Dn2CppTask*" }])
        ?? throw new NotSupportedException("Missing Stream.ReadWriteTask completion action");
}

internal sealed partial class MethodCompiler
{
    private string CompileStreamRuntimeBody()
    {
        if (_method.Name == "RunReadWriteTask")
        {
            // CoreLib stores TaskScheduler.Default and calls ScheduleAndStart(false).
            // The native task implementation claims and publishes both together.
            Emit("dn2cpp_task_start((Dn2CppTask*)a0, dn2cpp_taskscheduler_default());");
        }
        else
        {
            // NativeAOT's StreamIntrinsics compares ldvirtftn with ldftn for
            // both methods. This also detects a single inherited override.
            var (begin, end) = CoreIntrinsics.StreamApmSlots(_method);
            string Overridden(MethodInfo slot) =>
                $"((Dn2CppObject*)a0)->type->vtable[{ClassSlotOperand(slot)}] != (void*)&{slot.Emittable.CppName}";
            Emit($"return {Overridden(begin)} || {Overridden(end)};");
        }
        return RenderWrapperBody("Stream runtime");
    }

    private bool TryEmitStreamTaskSetup(string name, MethodSignature<TypeDesc> sig)
    {
        if (name == ".ctor" && sig.ParameterTypes is [
            { Class.Context.TypeArgs: [{ IsObject: true }, { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }] },
            { IsObject: true }, { Class.FullName: "System.Threading.CancellationToken" },
            { Class.FullName: "System.Threading.Tasks.TaskCreationOptions" }])
        {
            var options = Pop();
            var token = Pop();
            var state = Pop();
            var action = Pop();
            var task = Pop();
            Emit($"dn2cpp_task_init_cold_i4_state((Dn2CppTask*)({task.Expr}), (Dn2CppObject*)({action.Expr}), "
                + $"(Dn2CppObject*)({state.Expr}), {options.Expr}, ({token.Expr}).source);");
            return true;
        }
        if (name == "AddCompletionAction" && sig.ParameterTypes is [
            { Class.FullName: "System.Threading.Tasks.ITaskCompletionAction" },
            { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }])
        {
            // ReadWriteTask registers itself before scheduling and its own
            // Invoke implementation restores the captured ExecutionContext.
            var before = Pop();
            var action = Pop();
            var task = Pop();
            if (before.Expr != "0" && ConstIntOf(before) != 0)
                throw new NotSupportedException("Stream completion requires append order");
            var invoke = CoreIntrinsics.StreamCompletionMethod(_method.DeclaringClass);
            string type = CppTypes.Of(TypeDesc.MakeClass(_method.DeclaringClass));
            Emit($"dn2cpp_task_add_completion_action((Dn2CppTask*)({task.Expr}), (Dn2CppObject*)({action.Expr}), "
                + $"[](Dn2CppObject* obj, Dn2CppTask* done) {{ {invoke.Emittable.CppName}(({type})obj, done); }});");
            return true;
        }
        return false;
    }
}
