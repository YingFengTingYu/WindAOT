using System.Runtime.Versioning;
using System.Security.AccessControl;

[assembly: SupportedOSPlatform("windows")]

foreach (var mode in new[] { EventResetMode.AutoReset, EventResetMode.ManualReset })
{
    using var signal = EventWaitHandleAcl.Create(true, mode, null, out bool created,
        new EventWaitHandleSecurity());
    if (!created || !signal.WaitOne(0) || signal.WaitOne(0) != (mode == EventResetMode.ManualReset))
        throw new InvalidOperationException("Initial state or reset mode lost");
    if (!signal.Reset() || signal.WaitOne(0) || !signal.Set() || !signal.WaitOne(0))
        throw new InvalidOperationException("Cannot reset or signal event");
}
Console.WriteLine("Events with explicit descriptors honored both reset modes");

string name = "WindAOT-" + Guid.NewGuid().ToString("N");
using var first = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool owner);
using var second = new EventWaitHandle(true, EventResetMode.ManualReset, name, out bool duplicate);
if (!owner || duplicate || second.WaitOne(0) || !second.Set() || !first.WaitOne(1000) || second.WaitOne(0))
    throw new InvalidOperationException("Named event was not shared");
Console.WriteLine("Named event preserved state and original reset mode");
