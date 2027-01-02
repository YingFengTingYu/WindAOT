using System.Diagnostics;
using System.Reflection;

if (args.Length > 1 || args.Length == 1 && args[0] is not ("phone80" or "proof")) return 2;
bool phone80 = args is ["phone80"];
var getter64 = typeof(Environment).GetProperty(nameof(Environment.TickCount64))!.GetMethod!;
var getter32 = typeof(Environment).GetProperty(nameof(Environment.TickCount))!.GetMethod!;

static void MustRefuse(Func<long> query)
{
    try { query(); }
    catch (PlatformNotSupportedException) { return; }
    catch (TargetInvocationException e) when (e.InnerException is PlatformNotSupportedException) { return; }
    throw new InvalidOperationException("Unbiased uptime should not be available.");
}

long start = Stopwatch.GetTimestamp();
using var gate = new SemaphoreSlim(0, 1);
if (gate.Wait(40) || Stopwatch.GetElapsedTime(start).Ticks <= 0) return 3;
gate.Release();
if (!gate.Wait(0)) return 4;

if (phone80)
{
    MustRefuse(() => Environment.TickCount64);
    MustRefuse(() => Environment.TickCount);
    MustRefuse(() => (long)getter64.Invoke(null, null)!);
    MustRefuse(() => (int)getter32.Invoke(null, null)!);
    Console.WriteLine("PASS Stopwatch, timeout and unbiased uptime refusal");
    return 0;
}

// Direct calls use the intrinsic, reflection needs the retained getter.
// Compare in one interval and use modulo arithmetic at a 32-bit rollover.
long first = Environment.TickCount64;
long retained = (long)getter64.Invoke(null, null)!;
int low = Environment.TickCount;
int retainedLow = (int)getter32.Invoke(null, null)!;
if (gate.Wait(60)) return 5;
long end = Environment.TickCount64;
if (first < 0 || retained < first || retained > end || end <= first ||
    unchecked((uint)(low - first)) > end - first ||
    unchecked((uint)(retainedLow - first)) > end - first)
    return 6;
Console.WriteLine("PASS Stopwatch, timeout and direct/reflected uptime");
return args is ["proof"] ? 74 : 0;
