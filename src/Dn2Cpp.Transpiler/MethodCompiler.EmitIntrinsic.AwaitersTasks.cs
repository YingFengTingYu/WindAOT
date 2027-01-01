using System.Reflection.Metadata;
using System.Text;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private string TaskTypeInfo(TypeDesc managedType, int token)
    {
        if (managedType is not { Kind: TypeKind.Class, Class.IntrinsicCppName: "Dn2CppTask*" })
            throw new InvalidOperationException(
                $"{Method.DeclaringClass.FullName}.{Method.Name}: cannot stamp non-Task type {managedType}");
        Comp.NoteIntrinsicInterfaces("System.Threading.Tasks.Task");
        if (SharedTrial && Compilation.ContainsCanonPlaceholder(managedType))
            return "(const Dn2CppTypeInfo*)"
                + RgctxSlotAccess(RgctxSlotKind.TaskTypeInfo, token, "task typeinfo", managedType);
        return TypeInfoExpr(managedType)
            ?? throw new InvalidOperationException(
                $"{Method.DeclaringClass.FullName}.{Method.Name}: Task type {managedType} has no runtime identity");
    }

    private string TaskTypeInfo(TypeDesc managedType) => TaskTypeInfo(managedType, _callSiteToken);

    private string StampTask(string expression, TypeDesc managedType, int token) =>
        $"dn2cpp_task_stamp({expression}, {TaskTypeInfo(managedType, token)})";

    private string StampTask(string expression, TypeDesc managedType) =>
        StampTask(expression, managedType, _callSiteToken);

    private void PushStampedTask(string expression, TypeDesc managedType) =>
        Push(StackKind.Ref, "Dn2CppTask*", StampTask(expression, managedType));

    /// <summary>The task of <paramref name="builder"/>, whose method returns
    /// <paramref name="taskLike"/>.</summary>
    private string BuilderTask(StackEntry builder, TypeDesc taskLike)
    {
        string read = Comp.AdoptedTaskShowsIdentity(taskLike.Class!)
            ? "dn2cpp_asyncbuilder_own_task" : "dn2cpp_asyncbuilder_task";
        return $"{read}((Dn2CppAsyncBuilder*)({builder.Expr}))";
    }

    private TypeDesc TaskTypeForResult(TypeDesc resultType)
    {
        var task = Comp.FindGenericInstantiation("System.Threading.Tasks", "Task`1", [resultType])
            ?? throw new InvalidOperationException(
                $"{Method.DeclaringClass.FullName}.{Method.Name}: Task<{resultType}> is not in the completed image");
        return TypeDesc.MakeClass(task);
    }

    private TypeDesc? TaskBackingType(TypeDesc taskLikeType)
    {
        if (taskLikeType is not { Kind: TypeKind.Class, Class: { } cls })
            return null;
        if (cls.IntrinsicCppName == "Dn2CppTask*")
            return taskLikeType;
        if (Comp.GenericDefFullName(cls) == "System.Threading.Tasks.ValueTask"
            || Comp.AdoptedAsyncKey(cls) == "System.Threading.Tasks.ValueTask")
            return cls.Context.TypeArgs.Length == 0
                ? Comp.FindClassByFullName("System.Threading.Tasks.Task") is { } task
                    ? TypeDesc.MakeClass(task) : null
                : TaskTypeForResult(cls.Context.TypeArgs[0]);
        return null;
    }

    /// <summary>Read the result out of an awaited task (<c>taskExpr</c> must already be
    /// normalized through <c>dn2cpp_vtask</c> for the ValueTask family): block until it
    /// leaves the pending state, re-raise its fault, then push the result unless the
    /// awaiter is the void one.
    ///
    /// <para>The block is what makes the sync-over-async idiom correct: without it a
    /// still-PENDING task's unset result slot is read as the answer, so an
    /// <c>async ValueTask&lt;T&gt;</c> method that suspends silently returns default(T).
    /// <c>dn2cpp_vts_block</c> returns immediately on a completed task, so the
    /// await-resume path is unchanged. It blocks for a builder- or Task-backed ValueTask,
    /// as the CLR does, and for an <c>IValueTaskSource</c>-backed one with no registered
    /// continuation reads the source's own GetResult instead — a pending source refuses
    /// it itself, so the exception is the one real .NET raises.</para>
    ///
    /// <para><c>taskExpr</c> is re-evaluated per statement rather than spilled to a temp:
    /// it is a pure read off an already-spilled stack temp, and minting a temp here would
    /// renumber every later temp in the method.</para>
    /// </summary>
    private void EmitAwaitedTaskResult(string taskExpr, TypeDesc returnType)
    {
        Emit($"dn2cpp_vts_block({taskExpr});");
        Emit($"dn2cpp_task_throw_if_faulted({taskExpr});");
        if (!returnType.IsVoid) // the ValueTask<T> / ValueTaskAwaiter<T> forms
            PushTaskResult(taskExpr, returnType);
    }

    private static string ValueTaskConstruction(string task, bool fromTask) => fromTask
        ? $"Dn2CppValueTask::from_task({task})"
        : $"Dn2CppValueTask{{ {task}, Dn2CppValueTask::Result }}";

    private bool ValueTaskWrapsTask(MethodSignature<TypeDesc> sig, EntityHandle constructor)
    {
        if (sig.ParameterTypes is not [{ Kind: TypeKind.Class, Class: { } parameter }]
            || Comp.GenericDefFullName(parameter) != "System.Threading.Tasks.Task")
            return false;
        // For ValueTask<Task<T>> a Task<T> is an inline result. Consult the
        // declaration before substituting !0, for both call and newobj.
        return constructor.Kind != HandleKind.MemberReference
            || _reader.GetMemberReference((MemberReferenceHandle)constructor)
                .DecodeMethodSignature(RawSignatureProvider.Instance, null).ParameterTypes is not ["!0"];
    }

    // CoreLib compares source/token or Task identity when either value has
    // an object. Only two inline results run EqualityComparer<TResult>.Default.
    private void EmitValueTaskEquality(string name, TypeDesc valueType)
    {
        var other = Pop();
        var receiver = Pop();
        string left = NewTemp("Dn2CppValueTask");
        string right = NewTemp("Dn2CppValueTask");
        string same = NewTemp("bool");
        string first = name == "Equals" ? $"*(Dn2CppValueTask*)({receiver.Expr})" : receiver.Expr;
        Emit($"{left} = {first};");
        Emit($"{right} = {other.Expr};");
        Emit($"{same} = {left}.same_backing({right});");
        if (valueType.Class?.Context.TypeArgs is [var resultType])
        {
            Emit($"if ({same} && {left}.storage == Dn2CppValueTask::Result) {{");
            PushTaskResult($"dn2cpp_vtask({left}.task)", resultType);
            var a = Pop();
            PushTaskResult($"dn2cpp_vtask({right}.task)", resultType);
            var b = Pop();
            Emit($"{same} = {EqualityEqualsExpr(resultType, a, b)};");
            Emit("}");
        }
        Push(StackKind.I4, "int32_t", name == "op_Inequality" ? $"(int32_t)!{same}" : $"(int32_t){same}");
    }

    private void EmitValueTaskAsTask(TypeDesc taskType, bool preserve)
    {
        string value = NewTemp("Dn2CppValueTask");
        Emit($"{value} = *(Dn2CppValueTask*)({Pop().Expr});");
        if (preserve)
            Emit($"if ({value}.storage == Dn2CppValueTask::Source) {{");
        Emit($"if ({value}.materialize_result()) {{");
        string completed;
        if (taskType.Class?.Context.TypeArgs is [var resultType])
        {
            PushTaskResult($"dn2cpp_vtask({value}.task)", resultType);
            completed = CompletedTaskForValue(Pop(), resultType, taskType);
        }
        else
        {
            var site = _callSiteToken == 0 ? Method.Handle : SRME.EntityHandle(_callSiteToken);
            Comp.RequireCompletedTaskAccessor(Module, site);
            completed = Compilation.CompletedTaskAccessor + "()";
        }
        Emit($"{value}.task = {completed};");
        Emit("}");
        if (preserve)
        {
            Emit($"{value}.storage = Dn2CppValueTask::Task;");
            Emit("}");
            Push(StackKind.Struct, "Dn2CppValueTask", value);
        }
        else
            Push(StackKind.Ref, "Dn2CppTask*", $"{value}.task");
    }

    private bool TryEmitAwaitersTasksIntrinsic(string declType, string name, MethodSignature<TypeDesc> sig)
    {
        switch (declType, name)
        {

            case ("System.Runtime.CompilerServices.TaskAwaiter", "get_IsCompleted"):
            {
                // A task is "completed" once it leaves the pending state (success
                // or fault); a pending task drives MoveNext down the suspend path.
                var a = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(((Dn2CppTaskAwaiter*)({a.Expr}))->task->status != DN2CPP_TASK_PENDING ? 1 : 0)");
                return true;
            }
            case ("System.Runtime.CompilerServices.TaskAwaiter", "GetResult"):
            {
                var a = Pop();
                // The sync-over-async idiom: on a still-PENDING task this must block
                // (drain the scheduler, like Task.Result), not read the unset result
                // slot. dn2cpp_task_block also raises the task's fault, and on a completed
                // task does nothing else, so the await-resume path is unchanged.
                Emit($"dn2cpp_task_block(((Dn2CppTaskAwaiter*)({a.Expr}))->task);");
                if (!sig.ReturnType.IsVoid) // TaskAwaiter<T>.GetResult
                    PushTaskResult($"(((Dn2CppTaskAwaiter*)({a.Expr}))->task)", sig.ReturnType);
                return true;
            }
            // Direct awaiter.OnCompleted(Action) — the delegate-continuation form. A
            // custom suspending awaitable that wraps a Task forwards its continuation
            // here (e.g. `_t.GetAwaiter.OnCompleted(cont)`); register the Action to
            // run when the task completes.
            case ("System.Runtime.CompilerServices.TaskAwaiter", "OnCompleted"):
            case ("System.Runtime.CompilerServices.TaskAwaiter", "UnsafeOnCompleted"):
            {
                var cont = Pop(); // Action continuation
                var a = Pop();    // this (ref Dn2CppTaskAwaiter)
                var token = SRME.EntityHandle(_callSiteToken);
                var owner = token.IsNil ? Method.Module : Comp.DeclaringDefinitionOf(Module, token)?.Module;
                bool postToContext = owner?.AssemblyName == "System.Private.CoreLib";
                Emit($"dn2cpp_task_on_completed_action(((Dn2CppTaskAwaiter*)({a.Expr}))->task, " +
                     $"{Cast(cont, "Dn2CppObject*")}, true, {(postToContext ? "true" : "false")}, {(name == "OnCompleted" ? "true" : "false")});");
                return true;
            }

            case ("System.Threading.Tasks.Task", "ConfigureAwait"):
            {
                var options = Pop();
                var t = Pop();
                string bits = Cast(options, "int32_t");
                if (sig.ParameterTypes[0] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean })
                    Push(StackKind.Struct, "Dn2CppConfiguredTaskAwaiter",
                        $"Dn2CppConfiguredTaskAwaiter{{ (Dn2CppTask*)({t.Expr}), ({bits}) & DN2CPP_AWAIT_CONTINUE_ON_CONTEXT }}");
                else
                {
                    // A Task<T> cast to Task uses the non-generic API, even if
                    // the runtime object still carries a result type.
                    bool generic = sig.ReturnType.Class is { Context.TypeArgs.Length: > 0 };
                    Push(StackKind.Struct, "Dn2CppConfiguredTaskAwaiter",
                        $"dn2cpp_task_configure_await((Dn2CppTask*)({t.Expr}), {bits}, {(generic ? "true" : "false")})");
                }
                // The bool overload selects only the continuation's context: no options.
                Top = Top with
                {
                    AwaitOptions = sig.ParameterTypes[0] is { Kind: TypeKind.Class, Class.FullName: "System.Threading.Tasks.ConfigureAwaitOptions" }
                        ? ConstIntOf(options) ?? AwaitOptionsNotLiteral
                        : 0,
                };
                return true;
            }
            case ("System.Runtime.CompilerServices.ConfiguredTaskAwaitable", "GetAwaiter"):
            case ("System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable", "GetAwaiter"):
            {
                var a = Pop();
                Push(StackKind.Struct, "Dn2CppConfiguredTaskAwaiter", $"(*(Dn2CppConfiguredTaskAwaiter*)({a.Expr}))");
                return true;
            }
            case ("ConfiguredTaskAwaiter", "get_IsCompleted"):
            {
                var a = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(((Dn2CppConfiguredTaskAwaiter*)({a.Expr}))->is_completed() ? 1 : 0)");
                return true;
            }
            case ("ConfiguredTaskAwaiter", "GetResult"):
            {
                var a = Pop();
                string awaiter = $"((Dn2CppConfiguredTaskAwaiter*)({a.Expr}))";
                Emit($"dn2cpp_configured_task_get_result({awaiter});");
                if (!sig.ReturnType.IsVoid) // ConfiguredTaskAwaiter<T>.GetResult
                    PushTaskResult($"{awaiter}->task", sig.ReturnType);
                return true;
            }
            // Same delegate-continuation form as TaskAwaiter above: a custom
            // awaitable (e.g. a third-party async task type's builder) forwards
            // its Action continuation through the configured awaiter.
            case ("ConfiguredTaskAwaiter", "OnCompleted"):
            case ("ConfiguredTaskAwaiter", "UnsafeOnCompleted"):
            {
                var cont = Pop(); // Action continuation
                var a = Pop();
                string awaiter = $"((Dn2CppConfiguredTaskAwaiter*)({a.Expr}))";
                Emit($"dn2cpp_configured_task_on_completed({awaiter}, {Cast(cont, "Dn2CppObject*")}, {(name == "OnCompleted" ? "true" : "false")});");
                return true;
            }

            // valueTask.ConfigureAwait(bool) -> ConfiguredValueTaskAwaitable(<T>)
            // wrapping the same task — the exact mirror of the Task case above.
            // ValueTask is a struct, so the receiver is a ref to the {task} struct.
            case ("System.Threading.Tasks.ValueTask", "ConfigureAwait"):
            {
                var capture = Pop();
                var v = Pop(); // ref this (ValueTask = {task} struct)
                Push(StackKind.Struct, "Dn2CppConfiguredTaskAwaiter",
                    $"Dn2CppConfiguredTaskAwaiter{{ ((Dn2CppValueTask*)({v.Expr}))->task, ({capture.Expr}) != 0 }}");
                return true;
            }
            // A ValueTask-derived awaiter may carry a NULL task — default(ValueTask)
            // is the BCL's "completed successfully" encoding (see dn2cpp_vtask in
            // dn2cpp.h) — so its readers normalize through dn2cpp_vtask.
            case ("ConfiguredValueTaskAwaiter", "get_IsCompleted"):
            {
                var a = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(dn2cpp_vtask_status(((Dn2CppConfiguredTaskAwaiter*)({a.Expr}))->task) != DN2CPP_TASK_PENDING ? 1 : 0)");
                return true;
            }
            case ("ConfiguredValueTaskAwaiter", "GetResult"):
            {
                var a = Pop();
                EmitAwaitedTaskResult($"dn2cpp_vtask(((Dn2CppConfiguredTaskAwaiter*)({a.Expr}))->task)", sig.ReturnType);
                return true;
            }
            // Delegate-continuation form; the NULL-task ("completed") encoding
            // normalizes through dn2cpp_vtask like the readers above.
            case ("ConfiguredValueTaskAwaiter", "OnCompleted"):
            case ("ConfiguredValueTaskAwaiter", "UnsafeOnCompleted"):
            {
                var cont = Pop(); // Action continuation
                var a = Pop();
                string awaiter = $"((Dn2CppConfiguredTaskAwaiter*)({a.Expr}))";
                Emit($"dn2cpp_vtask_on_completed_action(dn2cpp_vtask({awaiter}->task), {Cast(cont, "Dn2CppObject*")}, " +
                    $"{awaiter}->captures_context(), {(name == "OnCompleted" ? "true" : "false")});");
                return true;
            }

            // ---- AsyncIteratorMethodBuilder (`async IAsyncEnumerable<T>`) ----
            // Five members: Create, Complete, and the generic MoveNext / AwaitOnCompleted /
            // AwaitUnsafeOnCompleted drivers (TranslateAsyncGenericIntrinsic). Nothing ever
            // reads a task back out of it — an async iterator's results and faults flow
            // through the state machine's OWN ManualResetValueTaskSourceCore promise.
            case ("System.Runtime.CompilerServices.AsyncIteratorMethodBuilder", "Create"):
                Push(StackKind.Struct, "Dn2CppAsyncBuilder", "Dn2CppAsyncBuilder{}");
                return true;
            case ("System.Runtime.CompilerServices.AsyncIteratorMethodBuilder", "Complete"):
                // Dropped: completing the builder's unobservable task would hand the
                // scheduler an in-flight-accounting event for a task nobody awaits. The
                // enumerator's terminal state is already published by the promise
                // (SetResult(false) / SetException) the IL runs right next to this call.
                Pop(); // builder receiver
                return true;

            // ---- ValueTask / ValueTask<T> ----
            // ValueTask uses the Task machinery for suspension and completion.
            // The value also carries the origin of its backing storage for equality.
            // PoolingAsyncValueTaskMethodBuilder(<T>) shares every case: pooling is a CLR
            // state-machine-box allocation optimization this task model has no equivalent
            // of, so it lowers exactly like the non-pooling builder.
            case ("System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder", "Create"):
            case ("System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder", "Create"):
                Push(StackKind.Struct, "Dn2CppAsyncBuilder", "Dn2CppAsyncBuilder{}");
                return true;
            case ("System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder", "get_Task"):
            case ("System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder", "get_Task"):
            {
                // A successful synchronous result retains its inline identity.
                var b = Pop();
                string task = BuilderTask(b, sig.ReturnType);
                if (TaskBackingType(sig.ReturnType) is { } taskType)
                    task = StampTask(task, taskType);
                Push(StackKind.Struct, "Dn2CppValueTask", $"Dn2CppValueTask::from_builder({task})");
                return true;
            }
            case ("System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder", "SetResult"):
            case ("System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder", "SetResult"):
            {
                bool generic = sig.ParameterTypes.Length == 1;
                var v = generic ? Pop() : null;
                var b = Pop();
                EmitAsyncBuilderResult($"(Dn2CppAsyncBuilder*)({b.Expr})", v, generic ? sig.ParameterTypes[0] : null);
                return true;
            }
            case ("System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder", "SetException"):
            case ("System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder", "SetException"):
            {
                var e = Pop();
                var b = Pop();
                EmitCanceledExcRegistration();
                Emit($"dn2cpp_asyncbuilder_set_exception((Dn2CppAsyncBuilder*)({b.Expr}), (Dn2CppObject*)({e.Expr}));");
                return true;
            }
            case ("System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder", "SetStateMachine"):
            case ("System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder", "SetStateMachine"):
                Pop(); // arg
                Pop(); // this
                return true;

            // ---- AsyncVoidMethodBuilder (the `async void` driver) ----
            // Same Dn2CppAsyncBuilder over a task and the same state-machine drive path
            // (Start / AwaitOnCompleted / AwaitUnsafeOnCompleted route through
            // TranslateAsyncGenericIntrinsic). Only the ends differ: an async void exposes
            // no Task, so there is no get_Task, SetResult takes no result value, and
            // SetException re-raises off the synchronous stack instead of faulting an
            // awaitable Task. The allocated task is never observed, so an uncompleted one
            // is simply GC'd.
            case ("System.Runtime.CompilerServices.AsyncVoidMethodBuilder", "Create"):
                Push(StackKind.Struct, "Dn2CppAsyncBuilder", "Dn2CppAsyncBuilder{ dn2cpp_task_alloc() }");
                return true;
            case ("System.Runtime.CompilerServices.AsyncVoidMethodBuilder", "SetResult"):
            {
                // No result value — completing the unobserved task fires no awaiters (an
                // async void has none), it just settles the uniform struct's task.
                var b = Pop();
                Emit($"dn2cpp_task_set_result(((Dn2CppAsyncBuilder*)({b.Expr}))->task, 0);");
                return true;
            }
            case ("System.Runtime.CompilerServices.AsyncVoidMethodBuilder", "SetException"):
            {
                // Real .NET surfaces an async void fault as an unhandled exception on the
                // captured SynchronizationContext (or the ThreadPool), crashing the process.
                // dn2cpp_task_throw_async models that, so the fault is re-raised rather than
                // swallowed onto the builder's unobserved task. The SynchronizationContext is
                // not honored, matching the dropped-context treatment across the threading
                // surface.
                var e = Pop();
                var b = Pop(); // builder receiver — the fault does not flow through its task
                Emit($"dn2cpp_task_throw_async((Dn2CppObject*)({e.Expr}), nullptr);");
                return true;
            }
            case ("System.Runtime.CompilerServices.AsyncVoidMethodBuilder", "SetStateMachine"):
                Pop(); // arg
                Pop(); // this
                return true;

            // The `call instance.ctor` form (`var vt = new ValueTask<T>(x)` lowers to
            // ldloca + call, not newobj): write the {task} struct through the address.
            // (The newobj expression form is handled in TranslateNewobj.)
            case ("System.Threading.Tasks.ValueTask", ".ctor"):
            {
                // The source-backed 2-arg ctor (IValueTaskSource(<T>), short) — bridge the
                // source onto a pending runtime task, exactly as the newobj form does.
                // It MUST be matched on the parameter shape before the 1-arg arms: those
                // pop a single argument, so letting a 2-arg ctor fall into them would
                // silently leave the token on the IL stack and shift every later operand.
                if (sig.ParameterTypes is [{ Kind: TypeKind.Class, Class: { IsInterface: true } vtsItf },
                                            { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int16 }])
                {
                    string awaiter = ValueTaskSourceAwaiter(vtsItf);
                    var vtsSelf = Pop(); // ref this (address of the ValueTask being initialized)
                    Emit(StoreThrough(vtsSelf, "Dn2CppValueTask", awaiter, release: true));
                    Emit($"dn2cpp_gc_write_barrier_if_heap((void*)({vtsSelf.Expr}));");
                    return true;
                }
                if (sig.ParameterTypes.Length != 1)
                    throw new NotSupportedException(
                        $"{Method.DeclaringClass.FullName}.{Method.Name}: ValueTask ctor shape " +
                        $"({sig.ParameterTypes.Length} args) has no intrinsic mapping");
                var arg = Pop();
                var self = Pop(); // ref this (address of the ValueTask being initialized)
                bool fromTask = ValueTaskWrapsTask(sig, SRME.EntityHandle(_callSiteToken));
                string task = fromTask
                    ? $"(Dn2CppTask*)({arg.Expr})"
                    : StampTask(TaskFromResult(arg, sig.ParameterTypes[0]), TaskTypeForResult(sig.ParameterTypes[0]));
                Emit(StoreThrough(self, "Dn2CppValueTask", ValueTaskConstruction(task, fromTask), release: true));
                Emit($"dn2cpp_gc_write_barrier_if_heap((void*)({self.Expr}));");
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "GetAwaiter"):
            {
                var v = Pop();
                Push(StackKind.Struct, "Dn2CppTaskAwaiter", $"Dn2CppTaskAwaiter{{ ((Dn2CppValueTask*)({v.Expr}))->task }}");
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "op_Equality" or "op_Inequality")
                when !sig.Header.IsInstance && sig.ParameterTypes.Length == 2:
            case ("System.Threading.Tasks.ValueTask", "Equals")
                when sig.Header.IsInstance && sig.ParameterTypes is [{ Class.IntrinsicCppName: "Dn2CppValueTask" }]:
                EmitValueTaskEquality(name, sig.ParameterTypes[0]);
                return true;
            // The ValueTask read paths normalize a possibly-NULL task through
            // dn2cpp_vtask: default(ValueTask) is the BCL's "completed successfully"
            // encoding (`_obj == null`), produced by e.g. MemoryStream.WriteAsync's
            // synchronous-completion `return default`.
            case ("System.Threading.Tasks.ValueTask", "Preserve")
                when sig.Header.IsInstance && sig.ParameterTypes.Length == 0 && CppTypes.Of(sig.ReturnType) == "Dn2CppValueTask":
            {
                EmitValueTaskAsTask(TaskBackingType(sig.ReturnType)
                    ?? throw new InvalidOperationException($"No backing task for {sig.ReturnType}"), preserve: true);
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "AsTask"):
            {
                EmitValueTaskAsTask(sig.ReturnType, preserve: false);
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "get_IsCompleted"):
            {
                var v = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(dn2cpp_vtask_status(((Dn2CppValueTask*)({v.Expr}))->task) != DN2CPP_TASK_PENDING ? 1 : 0)");
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "get_Result"):
            {
                var v = Pop();
                EmitAwaitedTaskResult($"dn2cpp_vtask(((Dn2CppValueTask*)({v.Expr}))->task)", sig.ReturnType);
                return true;
            }
            // ValueTask.FromCanceled(CancellationToken) -> a pre-completed CANCELED
            // ValueTask (the {task} struct over a canceled task; awaiting it throws
            // OperationCanceledException, like an awaited canceled Task.Delay). The
            // generic FromCanceled<TResult> binds in TranslateGenericIntrinsic. Real
            // .NET throws ArgumentOutOfRangeException when the token is NOT canceled;
            // that validation is not modeled (the guard callers only take the branch
            // on an already-canceled token).
            case ("System.Threading.Tasks.ValueTask", "FromCanceled"):
            {
                string canceled = EmitFromCanceledTask(sig.ParameterTypes, allowCapturedException: false);
                string task = TaskBackingType(sig.ReturnType) is { } taskType
                    ? StampTask(canceled, taskType) : canceled;
                Push(StackKind.Struct, "Dn2CppValueTask", $"Dn2CppValueTask::from_task({task})");
                return true;
            }
            // ValueTask.FromException(Exception) -> a pre-completed faulted ValueTask;
            // the mirror of Task.FromException, wrapped in the {task} struct.
            case ("System.Threading.Tasks.ValueTask", "FromException") when sig.ParameterTypes.Length == 1:
            {
                var ex = Pop();
                string task = $"dn2cpp_task_from_exception({Cast(ex, "Dn2CppObject*")})";
                if (TaskBackingType(sig.ReturnType) is { } taskType)
                    task = StampTask(task, taskType);
                Push(StackKind.Struct, "Dn2CppValueTask", $"Dn2CppValueTask::from_task({task})");
                return true;
            }
            // CoreLib ValueTask.CompletedTask is default(ValueTask).
            case ("System.Threading.Tasks.ValueTask", "get_CompletedTask"):
            {
                Push(StackKind.Struct, "Dn2CppValueTask", "Dn2CppValueTask{}");
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "get_IsFaulted"):
            {
                var v = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(dn2cpp_vtask_status(((Dn2CppValueTask*)({v.Expr}))->task) == DN2CPP_TASK_FAULTED ? 1 : 0)");
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "get_IsCanceled"):
            {
                var v = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(dn2cpp_vtask_status(((Dn2CppValueTask*)({v.Expr}))->task) == DN2CPP_TASK_CANCELED ? 1 : 0)");
                return true;
            }
            case ("System.Threading.Tasks.ValueTask", "get_IsCompletedSuccessfully"):
            {
                var v = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(dn2cpp_vtask_status(((Dn2CppValueTask*)({v.Expr}))->task) == DN2CPP_TASK_SUCCEEDED ? 1 : 0)");
                return true;
            }
            case ("System.Runtime.CompilerServices.ValueTaskAwaiter", "get_IsCompleted"):
            {
                var a = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(dn2cpp_vtask_status(((Dn2CppTaskAwaiter*)({a.Expr}))->task) != DN2CPP_TASK_PENDING ? 1 : 0)");
                return true;
            }
            case ("System.Runtime.CompilerServices.ValueTaskAwaiter", "GetResult"):
            {
                var a = Pop();
                EmitAwaitedTaskResult($"dn2cpp_vtask(((Dn2CppTaskAwaiter*)({a.Expr}))->task)", sig.ReturnType);
                return true;
            }
            // Delegate-continuation form (mirrors TaskAwaiter.OnCompleted): a
            // custom async task type's builder awaiting a ValueTask forwards its
            // Action continuation here. dn2cpp_vtask normalizes the NULL-task
            // ("completed") encoding to a real completed task first.
            case ("System.Runtime.CompilerServices.ValueTaskAwaiter", "OnCompleted"):
            case ("System.Runtime.CompilerServices.ValueTaskAwaiter", "UnsafeOnCompleted"):
            {
                var cont = Pop(); // Action continuation
                var a = Pop();    // this (ref Dn2CppTaskAwaiter)
                Emit($"dn2cpp_vtask_on_completed_action(dn2cpp_vtask(((Dn2CppTaskAwaiter*)({a.Expr}))->task), " +
                     $"{Cast(cont, "Dn2CppObject*")}, true, {(name == "OnCompleted" ? "true" : "false")});");
                return true;
            }

            // ---- cancellation ----
            case ("System.Threading.CancellationTokenSource", ".ctor") when IsProviderTimerSignature(sig):
                EmitProviderSourceConstructor(allocate: false);
                return true;
            case ("System.Threading.CancellationTokenSource", "InitializeWithTimer") when IsProviderTimerSignature(sig):
            {
                var initialize = _c.ReachIntrinsicStaticMethod("Dn2Cpp.Runtime.CancellationTimers", "Initialize",
                    m => m.Module.AssemblyName == "Dn2Cpp.Runtime" && m.Signature.ReturnType.IsVoid
                        && m.Signature.ParameterTypes is [{ Class.FullName: "System.Threading.CancellationTokenSource" },
                            { Class.FullName: "System.TimeSpan" }, { Class.FullName: "System.TimeProvider" }]);
                EmitManagedCall(initialize, isCallvirt: false);
                return true;
            }
            case ("System.Threading.CancellationTokenSource", ".ctor") when sig.Header.IsInstance
                && sig.ReturnType.IsVoid && (sig.ParameterTypes.Length == 0
                    || sig.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }]
                    || sig.ParameterTypes is [{ } duration] && IsTimeSpan(duration)):
            {
                // A base constructor call initializes the native prefix in place.
                var delay = sig.ParameterTypes.Length == 1 ? Pop() : null;
                var receiver = Pop();
                string source = NewTemp("Dn2CppCancelSource*");
                Emit($"{source} = (Dn2CppCancelSource*)({receiver.Expr});");
                Emit($"dn2cpp_cts_init({source});");
                if (delay is not null)
                    Emit($"dn2cpp_cts_initial_delay({source}, {CancellationInitialDelay(sig.ParameterTypes[0], delay)});");
                EmitCanceledExcRegistration();
                _c.NoteIntrinsicInterfaces("System.Threading.CancellationTokenSource");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "TryReset") when sig.Header.IsInstance
                && sig.ParameterTypes.Length == 0
                && sig.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }:
            {
                var source = Pop();
                Push(StackKind.I4, "int32_t", $"dn2cpp_cts_try_reset((Dn2CppCancelSource*)({source.Expr}))");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "Cancel"):
            {
                string throwOnFirstException = sig.ParameterTypes.Length == 0
                    ? "false" : $"({Pop().Expr}) != 0";
                var s = Pop();
                Emit($"dn2cpp_cts_cancel((Dn2CppCancelSource*)({s.Expr}), {throwOnFirstException});");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "CancelAsync") when sig.Header.IsInstance
                && sig.ParameterTypes.Length == 0 && sig.ReturnType.Class?.FullName == "System.Threading.Tasks.Task":
            {
                var site = _callSiteToken == 0 ? Method.Handle : SRME.EntityHandle(_callSiteToken);
                Comp.RequireCompletedTaskAccessor(Module, site);
                var source = Pop();
                Push(StackKind.Ref, "Dn2CppTask*", $"dn2cpp_cts_cancel_async((Dn2CppCancelSource*)({source.Expr}), "
                    + $"{TaskTypeInfo(sig.ReturnType)}, {Compilation.CompletedTaskAccessor}())");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "get_Token"):
            {
                var s = Pop();
                Push(StackKind.Struct, "Dn2CppCancelToken", $"dn2cpp_cts_token((Dn2CppCancelSource*)({s.Expr}))");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "get_IsCancellationRequested"):
            {
                var s = Pop();
                Push(StackKind.I4, "int32_t", $"dn2cpp_cts_is_cancelled((Dn2CppCancelSource*)({s.Expr}))");
                return true;
            }
            // CancelAfter(TimeSpan) / CancelAfter(int): schedule the source to cancel after a
            // delay, on a dedicated one-shot timer thread. HttpClient.Timeout (default 100 s)
            // reaches here through PrepareCancellationTokenSource, so both overloads must map.
            case ("System.Threading.CancellationTokenSource", "CancelAfter"):
            {
                var arg = Pop();  // TimeSpan delay or int millisecondsDelay
                var s = Pop();    // this
                bool span = sig.ParameterTypes is [{ } p] && IsTimeSpan(p);
                string ms = span
                    ? $"(int64_t)dn2cpp_timespan_total({TSVal(arg)}, 10000LL)" // TimeSpan -> total ms
                    : $"(int64_t)({arg.Expr})";                                // millisecondsDelay
                string source = NewTemp("Dn2CppObject*");
                Emit($"{source} = {Cast(s, "Dn2CppObject*")};");
                if (CallIsVirtual)
                    Emit($"if ({source} == nullptr) dn2cpp_throw_null_reference();");
                Emit($"dn2cpp_cts_cancel_after((Dn2CppCancelSource*){source}, {ms}, "
                    + $"\"{(span ? "delay" : "millisecondsDelay")}\");");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "Dispose"):
                return TryEmitLifetimeDispose(declType, name, sig);
            // CancellationTokenSource.CreateLinkedTokenSource(...): a source that cancels
            // when any of its tokens does. The array and 1-/2-token overloads together —
            // the type is intrinsic, so a sibling left unmapped is not a fallback to real
            // IL, it is a loud transpile failure the first time some BCL path takes it, as
            // the ReadOnlySpan overload is.
            case ("System.Threading.CancellationTokenSource", "CreateLinkedTokenSource")
                when !sig.Header.IsInstance && sig.ParameterTypes is [{ Kind: TypeKind.Class, Class: { } linkedSpan }]
                    && Comp.GenericDefFullName(linkedSpan) == "System.ReadOnlySpan"
                    && linkedSpan.Context.TypeArgs is [{ } tokenType] && IsCancellationTokenValue(tokenType):
            {
                _c.NoteIntrinsicInterfaces("System.Threading.CancellationTokenSource");
                string span = SpanValue(Pop(), CppTypes.Of(sig.ParameterTypes[0]));
                Push(StackKind.Ref, "Dn2CppCancelSource*",
                    $"dn2cpp_cts_link_span((const Dn2CppCancelToken*){span}.f__reference, {span}.f__length)");
                return true;
            }
            case ("System.Threading.CancellationTokenSource", "CreateLinkedTokenSource")
                when sig.ParameterTypes is [{ Kind: TypeKind.SZArray }]
                    || sig.ParameterTypes.All(IsCancellationTokenValue):
            {
                _c.NoteIntrinsicInterfaces("System.Threading.CancellationTokenSource"); // IDisposable row
                // The array overload (params CancellationToken[]) vs the 1-/2-token ones.
                if (sig.ParameterTypes is [{ Kind: TypeKind.SZArray }])
                {
                    var arr = Pop();
                    Push(StackKind.Ref, "Dn2CppCancelSource*",
                        $"dn2cpp_cts_link_array((Dn2CppArrayN*)({arr.Expr}))");
                    return true;
                }
                // 2-token: link both. 1-token: link it against CancellationToken.None,
                // whose null source links nothing — so the result cancels with the one
                // token, which is the overload's meaning.
                string second = "nullptr";
                if (sig.ParameterTypes.Length == 2)
                    second = $"((Dn2CppCancelToken)({Pop().Expr})).source";
                string first = $"((Dn2CppCancelToken)({Pop().Expr})).source";
                Push(StackKind.Ref, "Dn2CppCancelSource*", $"dn2cpp_cts_link2({first}, {second})");
                return true;
            }

            // CancellationToken value struct: { Dn2CppCancelSource* source }.
            case ("System.Threading.CancellationToken", ".ctor"):
            {
                string value = EmitCancellationTokenCtorExpr(sig);
                var self = Pop(); // ref this
                Emit(StoreThrough(self, "Dn2CppCancelToken", value, release: true));
                Emit($"dn2cpp_gc_write_barrier_if_heap((void*)({self.Expr}));");
                return true;
            }
            case ("System.Threading.CancellationToken", "get_None"):
                Push(StackKind.Struct, "Dn2CppCancelToken", "Dn2CppCancelToken{ nullptr }");
                return true;
            case ("System.Threading.CancellationToken", "get_WaitHandle") when sig.Header.IsInstance
                && sig.ParameterTypes.Length == 0 && sig.ReturnType.Class?.FullName == "System.Threading.WaitHandle":
            {
                _c.NoteIntrinsicInterfaces("System.Threading.WaitHandle");
                var token = Pop();
                Push(StackKind.Ref, "Dn2CppObject*", $"dn2cpp_cts_wait_handle(((Dn2CppCancelToken*)({token.Expr}))->source)");
                return true;
            }
            case ("System.Threading.CancellationToken", "get_IsCancellationRequested"):
            {
                var t = Pop();
                Push(StackKind.I4, "int32_t", $"dn2cpp_cts_is_cancelled(((Dn2CppCancelToken*)({t.Expr}))->source)");
                return true;
            }
            case ("System.Threading.CancellationToken", "get_CanBeCanceled"):
            {
                var t = Pop();
                Push(StackKind.I4, "int32_t", $"(((Dn2CppCancelToken*)({t.Expr}))->source != nullptr ? 1 : 0)");
                return true;
            }
            // CancellationToken equality — .NET compares the underlying source by
            // reference (token1 == token2 iff they share a source, or both are None).
            // The two by-value struct arguments carry the source pointer directly.
            // Reached e.g. from AsyncOverSyncWithIoCancellation.InvokeAsync (the
            // sync-over-async file I/O wrapper) comparing its token against None.
            case ("System.Threading.CancellationToken", "op_Equality"):
            {
                var r = Pop();
                var l = Pop();
                Push(StackKind.I4, "int32_t",
                    $"((({l.Expr}).source) == (({r.Expr}).source) ? 1 : 0)");
                return true;
            }
            case ("System.Threading.CancellationToken", "op_Inequality"):
            {
                var r = Pop();
                var l = Pop();
                Push(StackKind.I4, "int32_t",
                    $"((({l.Expr}).source) != (({r.Expr}).source) ? 1 : 0)");
                return true;
            }
            // The named siblings of the operators above — same rule (identity of the
            // underlying source). The type is intrinsic, so a sibling left unmapped does
            // not fall back to real IL, it is a loud transpile failure.
            //
            // The receiver is a value type, so `this` arrives as a Dn2CppCancelToken*
            // while the operand is by value. The guard names the TYPED overload by the
            // operand's mapped C++ type; the boxing Equals(object) sibling is deliberately
            // not claimed — a loud "no intrinsic mapping" beats an unbox guessed at from a
            // type nobody checked.
            case ("System.Threading.CancellationToken", "Equals")
                when sig.ParameterTypes is [{ } eqp] && CppTypes.Of(eqp) == "Dn2CppCancelToken":
            {
                var other = Pop();
                var self = Pop();
                Push(StackKind.I4, "int32_t",
                    $"((((Dn2CppCancelToken*)({self.Expr}))->source) == (({other.Expr}).source) ? 1 : 0)");
                return true;
            }
            case ("System.Threading.CancellationToken", "Equals")
                when sig.ParameterTypes is [{ IsObject: true }]:
            {
                var other = Pop();
                var self = Pop();
                var token = Comp.FindClassByFullName("System.Threading.CancellationToken")
                    ?? throw new InvalidOperationException(
                        "System.Threading.CancellationToken is not loaded");
                string tokenTypeInfo = TypeInfoExpr(TypeDesc.MakeClass(token))
                    ?? throw new InvalidOperationException(
                        "System.Threading.CancellationToken has no type-info");
                string boxed = NewTemp("Dn2CppObject*");
                Emit($"{boxed} = {Cast(other, "Dn2CppObject*")};");
                Push(StackKind.I4, "int32_t",
                    $"(({boxed}) != nullptr && ({boxed})->type == {tokenTypeInfo} "
                    + $"&& ((Dn2CppCancelToken*)(({boxed}) + 1))->source == "
                    + $"((Dn2CppCancelToken*)({self.Expr}))->source ? 1 : 0)");
                return true;
            }
            case ("System.Threading.CancellationToken", "GetHashCode"):
            {
                var t = Pop();
                // Hash the identity the equality compares — the source pointer — so two
                // tokens the equality calls equal cannot hash apart. None (a null source)
                // hashes to 0.
                Push(StackKind.I4, "int32_t",
                    $"(int32_t)(uintptr_t)(((Dn2CppCancelToken*)({t.Expr}))->source)");
                return true;
            }
            case ("System.Threading.CancellationToken", "ThrowIfCancellationRequested"):
            {
                var t = Pop();
                EmitCanceledExcRegistration();
                Emit($"if (dn2cpp_cts_is_cancelled(((Dn2CppCancelToken*)({t.Expr}))->source)) dn2cpp_throw_canceled(((Dn2CppCancelToken*)({t.Expr}))->source);");
                return true;
            }
            // ---- The Register / UnsafeRegister family ----
            // Send is independent of ExecutionContext. Preserve the runtime bool
            // and distinguish a stateful callback with null state from an Action.
            case ("System.Threading.CancellationToken", "Register")
                when sig.ParameterTypes.Length is 2 or 3 &&
                    sig.ParameterTypes[^1] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean } &&
                    DelegateParamName(sig.ParameterTypes[0]) == (sig.ParameterTypes.Length == 2 ? "System.Action" : "System.Action_Object"):
            {
                bool stateful = sig.ParameterTypes.Length == 3;
                string ask = Cast(Pop(), "int32_t");
                string state = stateful ? Cast(Pop(), "Dn2CppObject*") : "nullptr";
                string callback = Cast(Pop(), "Dn2CppObject*");
                var token = Pop();
                string dispatch = "nullptr, -1";
                if (Comp.SynchronizationContextSend is { } send)
                {
                    string type = TypeInfoExpr(send.Signature.ParameterTypes[0])
                        ?? throw new InvalidOperationException("SendOrPostCallback has no runtime type info");
                    dispatch = $"{type}, {ClassSlotOperand(send)}";
                }
                Push(StackKind.Ref, "Dn2CppCancelReg*",
                    $"dn2cpp_cts_register_sync_v1(((Dn2CppCancelToken*)({token.Expr}))->source, {callback}, " +
                    $"{state}, {(stateful ? 1 : 0)}, {ask}, {dispatch})");
                return true;
            }
            case ("System.Threading.CancellationToken", "Register")
                when sig.ParameterTypes.Length == 1 && DelegateParamName(sig.ParameterTypes[0]) == "System.Action":
            {
                var cb = Pop();   // Action callback
                var t = Pop();    // ref this (CancellationToken value struct)
                Push(StackKind.Ref, "Dn2CppCancelReg*",
                    $"dn2cpp_cts_register(((Dn2CppCancelToken*)({t.Expr}))->source, (Dn2CppObject*)({cb.Expr}))");
                return true;
            }
            case ("System.Threading.CancellationToken", "Register" or "UnsafeRegister")
                when sig.ParameterTypes.Length == 2 && DelegateParamName(sig.ParameterTypes[0]) == "System.Action_Object":
            {
                var state = Pop(); // object state
                var cb = Pop();    // Action<object> callback
                var t = Pop();     // ref this (CancellationToken value struct)
                Push(StackKind.Ref, "Dn2CppCancelReg*",
                    $"dn2cpp_cts_register_state(((Dn2CppCancelToken*)({t.Expr}))->source, " +
                    $"(Dn2CppObject*)({cb.Expr}), (Dn2CppObject*)({state.Expr}), {(name == "Register" ? "true" : "false")})");
                return true;
            }
            // Register / UnsafeRegister(Action<object, CancellationToken> callback, object
            // state): the state-AND-token form. The callback runs as callback(state, token)
            // with the CANCELLING token — this source's own, which is what .NET hands it, so
            // a callback that re-reads IsCancellationRequested or ThrowIfCancellationRequested
            // sees the cancellation that invoked it.
            case ("System.Threading.CancellationToken", "Register" or "UnsafeRegister")
                when DelegateParamName(sig.ParameterTypes[0]) == "System.Action_Object_System_Threading_CancellationToken":
            {
                var tkState = Pop(); // object state
                var tkCb = Pop();    // Action<object, CancellationToken> callback
                var tkTok = Pop();   // ref this (CancellationToken value struct)
                Push(StackKind.Ref, "Dn2CppCancelReg*",
                    $"dn2cpp_cts_register_state_token(((Dn2CppCancelToken*)({tkTok.Expr}))->source, " +
                    $"(Dn2CppObject*)({tkCb.Expr}), (Dn2CppObject*)({tkState.Expr}), {(name == "Register" ? "true" : "false")})");
                return true;
            }
            // CancellationTokenRegistration.Dispose: detach the callback if it has not
            // fired yet (the handle is the reg-node pointer; `this` is a ref to it).
            case ("System.Threading.CancellationTokenRegistration", "Dispose"):
            {
                var t = Pop(); // ref this (Dn2CppCancelReg* value)
                Emit($"dn2cpp_cts_unregister(*((Dn2CppCancelReg**)({t.Expr})));");
                return true;
            }

            case ("System.Threading.CancellationTokenRegistration", "DisposeAsync")
                when sig.Header.IsInstance && sig.ParameterTypes.Length == 0
                    && sig.ReturnType.Class?.FullName == "System.Threading.Tasks.ValueTask":
            {
                var t = Pop();
                Push(StackKind.Struct, "Dn2CppValueTask",
                    $"dn2cpp_ctr_dispose_async(*((Dn2CppCancelReg**)({t.Expr})))");
                return true;
            }
            case ("System.Threading.CancellationTokenRegistration", "get_Token"):
            {
                var t = Pop(); // ref this (Dn2CppCancelReg* value)
                Push(StackKind.Struct, "Dn2CppCancelToken",
                    $"dn2cpp_ctr_token(*((Dn2CppCancelReg**)({t.Expr})))");
                return true;
            }
            case ("System.Threading.CancellationTokenRegistration", "Unregister"):
            {
                var t = Pop(); // ref this (Dn2CppCancelReg* value)
                Push(StackKind.I4, "int32_t",
                    $"dn2cpp_ctr_unregister(*((Dn2CppCancelReg**)({t.Expr})))");
                return true;
            }
            // Registration identity is the opaque registration node. Copies of one
            // registration compare equal; separately registered callbacks do not, and
            // every default/no-op registration is the null handle.
            case ("System.Threading.CancellationTokenRegistration", "op_Equality"):
            case ("System.Threading.CancellationTokenRegistration", "op_Inequality"):
            {
                var r = Pop();
                var l = Pop();
                string op = name == "op_Equality" ? "==" : "!=";
                Push(StackKind.I4, "int32_t", $"(({l.Expr}) {op} ({r.Expr}) ? 1 : 0)");
                return true;
            }
            case ("System.Threading.CancellationTokenRegistration", "Equals")
                when sig.ParameterTypes is [{ } eqp]
                    && CppTypes.Of(eqp) == "Dn2CppCancelReg*":
            {
                var other = Pop();
                var self = Pop();
                Push(StackKind.I4, "int32_t",
                    $"((*((Dn2CppCancelReg**)({self.Expr}))) == ({other.Expr}) ? 1 : 0)");
                return true;
            }
            case ("System.Threading.CancellationTokenRegistration", "Equals")
                when sig.ParameterTypes is [{ IsObject: true }]:
            {
                var other = Pop();
                var self = Pop();
                var registration = Comp.FindClassByFullName(
                    "System.Threading.CancellationTokenRegistration")
                    ?? throw new InvalidOperationException(
                        "System.Threading.CancellationTokenRegistration is not loaded");
                string typeInfo = TypeInfoExpr(TypeDesc.MakeClass(registration))
                    ?? throw new InvalidOperationException(
                        "CancellationTokenRegistration has no type-info expression");
                string boxed = NewTemp("Dn2CppObject*");
                Emit($"{boxed} = {Cast(other, "Dn2CppObject*")};");
                Push(StackKind.I4, "int32_t",
                    $"(({boxed}) != nullptr && ({boxed})->type == {typeInfo} " +
                    $"&& (*((Dn2CppCancelReg**)(({boxed}) + 1))) == " +
                    $"(*((Dn2CppCancelReg**)({self.Expr}))) ? 1 : 0)");
                return true;
            }
            case ("System.Threading.CancellationTokenRegistration", "GetHashCode"):
            {
                var t = Pop();
                Push(StackKind.I4, "int32_t",
                    $"(int32_t)(uintptr_t)(*((Dn2CppCancelReg**)({t.Expr})))");
                return true;
            }

            // ---- Task.Yield ----
            // Task.Yield returns a YieldAwaitable; GetAwaiter a YieldAwaiter.
            // Both are the stateless Dn2CppYieldAwaiter. IsCompleted is always
            // false, so a state-machine await always posts a resumption to the
            // captured context or to the run queue (TranslateAsyncGenericIntrinsic).
            case ("System.Threading.Tasks.Task", "Yield"):
                Push(StackKind.Struct, "Dn2CppYieldAwaiter", "Dn2CppYieldAwaiter{}");
                return true;
            case ("System.Runtime.CompilerServices.YieldAwaitable", "GetAwaiter"):
                Pop(); // ref awaitable (stateless)
                Push(StackKind.Struct, "Dn2CppYieldAwaiter", "Dn2CppYieldAwaiter{}");
                return true;
            case ("YieldAwaiter", "get_IsCompleted"):
                Pop(); // ref awaiter
                Push(StackKind.I4, "int32_t", "0"); // never completed -> always suspends
                return true;
            case ("YieldAwaiter", "GetResult"):
                Pop(); // ref awaiter — no result
                return true;
            // Delegate-continuation form: a custom async task type's builder
            // awaiting Task.Yield() forwards its Action continuation here. Post
            // it on this thread's run queue — the Action form of what the
            // builder's AwaitUnsafeOnCompleted lowering does for YieldAwaiter.
            case ("YieldAwaiter", "OnCompleted"):
            case ("YieldAwaiter", "UnsafeOnCompleted"):
            {
                var cont = Pop(); // Action continuation
                Pop();            // this (stateless)
                Emit($"dn2cpp_sched_post_action({Cast(cont, "Dn2CppObject*")}, {(name == "OnCompleted" ? "true" : "false")});");
                return true;
            }

            default:
                return false;
        }
    }
}
