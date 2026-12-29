using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

static class Program
{
    const string Key = "WindAOT.Tests.Feature";
    static bool Raw => AppContext.TryGetSwitch(Key, out bool value) && value;

    [FeatureSwitchDefinition(Key)]
    [FeatureGuard(typeof(RequiresDynamicCodeAttribute))]
    static bool Enabled => Raw;

    // Its unused setter must still prevent substitution after trimming.
    [FeatureSwitchDefinition(Key)]
    static bool Writable { get => Raw; set => AppContext.SetSwitch(Key, value); }

    [FeatureSwitchDefinition("WindAOT.Tests.feature")]
    static bool OtherCase => Raw;

    static bool CheckSwitch(bool raw, bool expected)
    {
        AppContext.SetSwitch(Key, raw);
        return Enabled == expected && Raw == raw && Writable == raw && OtherCase == raw;
    }

    static int CheckWeak(bool track)
    {
        object first = new(), next = new();
        WeakReference weak = new(first, track);
        WeakReference<object> typed = new(first, track);
        GCHandle slot = GCHandle.Alloc(first, track ? GCHandleType.WeakTrackResurrection : GCHandleType.Weak);
        try
        {
            GC.Collect();
            if (weak.TrackResurrection != track || !weak.IsAlive || weak.Target != first
                || !typed.TryGetTarget(out object? target) || target != first || slot.Target != first) return 1;
            weak.Target = null;
            typed.SetTarget(null!);
            slot.Target = null;
            if (weak.IsAlive || weak.Target != null || typed.TryGetTarget(out target)
                || target != null || slot.Target != null) return 2;
            weak.Target = next;
            typed.SetTarget(next);
            slot.Target = next;
            GC.Collect();
            if (!weak.IsAlive || weak.Target != next || !typed.TryGetTarget(out target)
                || target != next || slot.Target != next) return 3;
            GC.KeepAlive(first);
            GC.KeepAlive(next);
        }
        finally
        {
            slot.Free();
        }
        return slot.IsAllocated ? 4 : 0;
    }

    // Run without a managed debugger. Pass the expected feature value, then "mono" for Mono packs.
    static int Main(string[] args)
    {
        string mode = args.Length == 0 ? "dynamic" : args[0];
        bool mono = args.Length == 2 && args[1] == "mono";
        if (mode is not ("dynamic" or "false" or "true") || (args.Length > 1 && !mono)) return 64;
        if (!CheckSwitch(false, mode == "true")) return 1;
        if (!CheckSwitch(true, mode != "false")) return 2;
        int status = CheckWeak(false);
        if (status != 0) return 10 + status;
        status = CheckWeak(true);
        if (status != 0) return 20 + status;

        if (Debugger.IsAttached) return 30;
        GCMemoryInfo stats = GC.GetGCMemoryInfo();
        if (stats.HeapSizeBytes <= 0 || stats.TotalCommittedBytes < stats.HeapSizeBytes) return 31;
        if (stats.FragmentedBytes < 0 || stats.FragmentedBytes > stats.HeapSizeBytes) return 32;
        if (stats.HighMemoryLoadThresholdBytes < 0 || stats.MemoryLoadBytes < 0
            || stats.TotalAvailableMemoryBytes < 0) return 33;
        if (mono && stats.HeapSizeBytes != stats.TotalCommittedBytes) return 34;
        try
        {
            _ = GC.GetGCMemoryInfo(GCKind.Any);
            if (mono) return 35;
        }
        catch (PlatformNotSupportedException)
        {
            if (!mono) return 36;
        }
        Console.WriteLine("AndroidDiagnostics OK");
        return 0;
    }
}
