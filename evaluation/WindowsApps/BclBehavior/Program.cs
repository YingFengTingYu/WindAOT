using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

internal static class Program
{
    [ThreadStatic] private static int marker;

    private static int Synchronization()
    {
        const int timeout = 10000;
        var gate = new object();
        int phase = 0, owner = Environment.CurrentManagedThreadId;
        marker = 13;
        var worker = new Thread(() =>
        {
            lock (gate)
            {
                bool isolated = marker == 0 && Environment.CurrentManagedThreadId != owner;
                marker = 27;
                phase = isolated ? 1 : -1;
                Monitor.Pulse(gate);
                while (phase == 1)
                    if (!Monitor.Wait(gate, timeout)) { phase = -2; return; }
                if (phase == 2 && marker == 27 && Monitor.IsEntered(gate))
                    Interlocked.Exchange(ref phase, 3);
            }
        });
        lock (gate)
        {
            worker.Start();
            while (phase == 0)
                if (!Monitor.Wait(gate, timeout)) return 11;
            if (phase != 1 || marker != 13 || !Monitor.IsEntered(gate)) return 12;
            phase = 2;
            Monitor.PulseAll(gate);
        }
        if (!worker.Join(timeout) || Volatile.Read(ref phase) != 3) return 13;
        using var ready = new AutoResetEvent(false);
        if (ready.WaitOne(0)) return 14;
        var task = Task.Run(() =>
        {
            int previous = Interlocked.CompareExchange(ref phase, 4, 3);
            ready.Set();
            return previous;
        });
        if (!task.Wait(timeout) || task.Result != 3 || phase != 4) return 15;
        if (!ready.WaitOne(0) || ready.WaitOne(0)) return 16;
        return 0;
    }

    private static int Globalization()
    {
        CultureInfo culture = CultureInfo.InvariantCulture;
        if (CultureInfo.CurrentCulture.Name != "" || CultureInfo.CurrentUICulture.Name != "") return 21;
        if (12345.25.ToString("N2", culture) != "12,345.25") return 22;
        if (!decimal.TryParse("12,345.25", NumberStyles.Number, culture, out decimal value) ||
            value != 12345.25m) return 23;
        if (new DateTime(2024, 2, 29).ToString("yyyy-MM-dd", culture) != "2024-02-29") return 24;
        if (!string.Equals("Straße", "STRAßE", StringComparison.OrdinalIgnoreCase)) return 25;
        try { _ = new CultureInfo("fr-FR"); return 26; }
        catch (CultureNotFoundException) { return 0; }
    }

    [AttributeUsage(AttributeTargets.Method)]
    private sealed class MarkerAttribute(int code) : Attribute
    {
        public int Code { get; } = code;
    }

    private sealed class Payload
    {
        public int Value { get; set; }
        [Marker(31)] public int Add(int amount) => Value + amount;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Reflection([DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicParameterlessConstructor |
        DynamicallyAccessedMemberTypes.PublicMethods |
        DynamicallyAccessedMemberTypes.PublicProperties)] Type type)
    {
        object? target = Activator.CreateInstance(type);
        PropertyInfo? property = type.GetProperty("Value");
        MethodInfo? method = type.GetMethod("Add");
        if (target == null || property == null || method == null) return 31;
        property.SetValue(target, 37);
        if ((int)property.GetValue(target)! != 37) return 32;
        if ((int)method.Invoke(target, [5])! != 42) return 33;
        if (method.GetCustomAttribute<MarkerAttribute>()?.Code != 31) return 34;
        return 0;
    }

    private static int Main(string[] args)
    {
        bool jit = args.Length == 1 && args[0] == "--jit";
        if (args.Length != 0 && !jit) return 1;
        if (RuntimeFeature.IsDynamicCodeSupported != jit || RuntimeFeature.IsDynamicCodeCompiled != jit) return 2;
        int result = Synchronization();
        if (result != 0) return result;
        Console.WriteLine("PASS monitor, thread statics, task and event");
        result = Globalization();
        if (result != 0) return result;
        Console.WriteLine("PASS invariant globalization");
        result = Reflection(typeof(Payload));
        if (result == 0) Console.WriteLine("PASS reflection and dynamic code policy");
        return result;
    }
}
