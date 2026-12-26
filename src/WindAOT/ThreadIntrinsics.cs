using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal bool CountThreadAllocations { get; set; }
    internal bool CountTotalAllocations { get; set; }

    internal string InvokeFor(TypeReference type) =>
        DelegateInvoke(type.Definition().Methods.Single(m => m.Name == "Invoke"), new Binding(type));
}

internal sealed partial class MethodEmitter
{
    private bool ThreadIntrinsic(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName;
        string r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        if (owner == "System.OperationCanceledException" && name == "get_CancellationToken")
        {
            var token = Temp(result);
            Line($"{token.Name} = {{}};");
            Line($"if ({r}->bytes >= 3*sizeof(Ref)) store<Ref>(addr({token.Name}), load<Ref>(data({r}) + 2*sizeof(Ref)));");
            stack.Add(token);
            return true;
        }
        if (owner == "System.Threading.Tasks.TaskScheduler" && name == "get_Default") return Return(c.Shared(result));
        if (owner == "System.GC")
        {
            if (name == "GetAllocatedBytesForCurrentThread" && p.Length == 0)
            {
                c.CountThreadAllocations = true;
                Push(result, "thread_allocated_bytes");
                return true;
            }
            if (name == "GetTotalAllocatedBytes" && p.Length == 1 && p[0].MetadataType == MetadataType.Boolean)
            {
                // All managed allocation happens under the Windows heap gate,
                // so the exact counter serves both precision requests.
                c.CountTotalAllocations = true;
                Push(result, "total_allocated_bytes");
                return true;
            }
            if (name == "GetTotalMemory")
            {
                Line($"if ({X()}) collect();");
                return Return("live_bytes");
            }
            if (name == "CollectionCount") return Return("collection_count");
            if (name is "AddMemoryPressure" or "RemoveMemoryPressure")
            {
                Guard($"signed_bits({X()}) <= 0", "ArgumentOutOfRangeException");
                // A single allocation can cross the threshold after its pre-allocation GC.
                if (name == "AddMemoryPressure")
                    Line($"if (live_bytes >= next_collection || {X()} > next_collection - live_bytes) collect();");
                return true;
            }
            if (name == "SuppressFinalize")
            {
                Guard($"!{X()}", "ArgumentNullException");
                Line($"finalizers.erase({X()});");
                return true;
            }
        }
        if (owner == "System.Threading.Monitor")
        {
            switch (name)
            {
                case "Enter" when p.Length == 1: return Return($"monitor_enter({X()}, false)");
                case "Enter" when p.Length == 2: return Return($"monitor_enter({X()}, false, {Pointer(a[1])})");
                case "TryEnter" when p.Length == 1: return Return($"monitor_enter({X()}, true)");
                case "Exit": return Return($"monitor_leave({X()})");
                case "IsEntered": return Return($"monitor_owned({X()})");
                case "Wait" when p.Length == 1 || p.Length == 2 && p[1].MetadataType == MetadataType.Int32:
                    return Return($"monitor_wait({X()}, {(p.Length == 1 ? "INFINITE" : X(1))})");
                case "Pulse": return Return($"monitor_pulse({X()}, false)");
                case "PulseAll": return Return($"monitor_pulse({X()}, true)");
            }
        }
        if (owner == "System.Threading.Lock")
        {
            if (name == ".ctor") return Return($"allocate({c.Describe(env.Owner).Name}, 0)");
            if (name == "EnterScope")
            {
                Line($"monitor_enter({r}, false);");
                Check();
                var value = Temp(result);
                Line($"store<Ref>(addr({value.Name}), {r});");
                stack.Add(value);
                return true;
            }
            if (name == "Enter") return Return($"monitor_enter({r}, false)");
            if (name == "Exit") return Return($"monitor_leave({r})");
            if (name == "get_IsHeldByCurrentThread") return Return($"monitor_owned({r})");
        }
        if (owner == "System.Threading.Lock/Scope" && name == "Dispose")
        {
            Line($"if (load<Ref>({r})) {{ monitor_leave(load<Ref>({r})); store<Ref>({r}, nullptr); }}");
            Check();
            return true;
        }
        if (owner is "System.Threading.Volatile" or "System.Threading.Interlocked" ||
            owner == "System.Threading.Thread" && name is "VolatileRead" or "VolatileWrite")
        {
            if (name == "MemoryBarrier") return Return("std::atomic_thread_fence(std::memory_order_seq_cst)");
            if (p.Length == 0 || p[0] is not ByReferenceType br) return false;
            var t = br.ElementType;
            string dest = Pointer(a[0]), storage = c.Storage(t);
            string V(int i) => As(a[i], t);
            switch (name)
            {
                case "Read": case "VolatileRead": return Return(c.ReadValue(t, $"read_volatile<{storage}>({dest})"));
                case "Write": case "VolatileWrite": return Return($"write_volatile<{storage}>({dest}, {V(1)})");
                case "Exchange": return Return($"exchange_value<{storage}>({dest}, {V(1)})");
                case "CompareExchange": return Return($"compare_exchange_value<{storage}>({dest}, {V(1)}, {V(2)})");
                case "Increment": return Return($"add_value<{storage}>({dest}, 1u)");
                case "Decrement": return Return($"add_value<{storage}>({dest}, {storage}(-1))");
                case "Add": return Return($"add_value<{storage}>({dest}, {V(1)})");
            }
        }
        if (owner == "System.Threading.Thread")
        {
            switch (name)
            {
                case ".ctor" when p.Length == 1 && p[0].FullName == "System.Threading.ThreadStart":
                    Guard($"!{X()}", "ArgumentNullException");
                    return Return($"new_thread({c.Describe(env.Owner).Name}, {X()}, &{c.InvokeFor(p[0])})");
                case "get_CurrentThread": return Return($"current_thread({c.Describe(result).Name})");
                case "get_ManagedThreadId": return Return($"resource<WinThread>({r})->id");
                case "get_IsAlive": return Return($"resource<WinThread>({r})->handle && !wait_handle({r}, 0)");
                case "set_IsBackground": Line($"resource<WinThread>({r})->background = {X()} != 0;"); return true;
                case "get_IsBackground": return Return($"resource<WinThread>({r})->background");
                case "set_Name": return Return($"change_thread_name({r}, {X()})");
                case "set_Priority": return Return($"change_priority({r}, {X()})");
                case "SetApartmentState": Line($"resource<WinThread>({r})->apartment = int({X()});"); return true;
                case "Start" when p.Length == 0: return Return($"start_thread({r})");
                case "Join": return Return($"wait_handle({r}, {(p.Length == 0 ? "INFINITE" : X())})");
                case "Sleep" when p[0].MetadataType == MetadataType.Int32: return Return($"sleep_ms({X()})");
                case "Sleep" when p[0].FullName == "System.TimeSpan":
                    return Return($"sleep_ticks(load<uint64_t>(addr({X()})))");
                case "SpinWait" when p.Length == 1: return Return($"spin_thread({X()})");
                // SpinWait.SpinOnceCore asks the runtime to bound each busy
                // wait. Use a fixed cap before its existing yield/sleep policy.
                case "get_OptimalMaxSpinWaitsPerSpinIteration": return Return("64u");
                case "Yield": return Return("yield_thread()");
            }
        }
        if (owner is "System.Threading.EventWaitHandle" or "System.Threading.AutoResetEvent" or
            "System.Threading.ManualResetEvent" or "System.Threading.ManualResetEventSlim" or "System.Threading.WaitHandle")
        {
            switch (name)
            {
                case ".ctor" when create:
                    c.Constructed(env.Owner);
                    string manual = owner switch
                    {
                        "System.Threading.AutoResetEvent" => "false",
                        "System.Threading.EventWaitHandle" => X(1),
                        _ => "true"
                    };
                    return Return($"create_event({c.Describe(env.Owner).Name}, {manual}, {(a.Length > 0 ? X() : "false")})");
                case "get_IsSet": return Return($"wait_handle({r}, 0)");
                case "Set": return Return($"change_event({r}, true)");
                case "Reset": return Return($"change_event({r}, false)");
                case "Wait": case "WaitOne": return Return($"wait_handle({r}, {(p.Length == 0 ? "INFINITE" : X())})");
                case "get_SafeWaitHandle":
                    return Return($"safe_handle({c.Describe(result).Name}, reinterpret_cast<uintptr_t>(resource<KernelHandle>({r})->handle), false)");
                case "Dispose": return Return($"close_kernel({r})");
            }
        }
        if (owner == "System.Threading.SynchronizationContext")
        {
            if (name == ".ctor" && !create) return true;
            if (name == "get_Current") return Return("local_roots.context");
            if (name == "SetSynchronizationContext") { Line($"local_roots.context = {X()};"); return true; }
        }
        return false;
    }
}
