// Run against both the Mono and CoreCLR implementation packs with the collector enabled.
static void Reject(Action operation, string parameter)
{
    try { operation(); }
    catch (ArgumentOutOfRangeException ex) when (ex.ParamName == parameter) { return; }
    throw new Exception($"Expected ArgumentOutOfRangeException for {parameter}");
}

var retained = new byte[] { 47, 91 };
Func<int, int> count = GC.CollectionCount;
int before = count(0);
GC.Collect();
if (GC.CollectionCount(0) <= before) throw new Exception("Whole heap collection was not observed");
before = count(0);
Action<int> collect = GC.Collect;
collect(0);
GC.Collect(0, GCCollectionMode.Forced);
GC.Collect(0, GCCollectionMode.Forced, true);
GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, false);
GC.WaitForPendingFinalizers();
if (count(0) <= before || retained[0] != 47 || retained[1] != 91)
    throw new Exception("Generation collection or root retention failed");
GC.KeepAlive(retained);

Reject(() => collect(-1), "generation");
Reject(() => GC.Collect(-1, (GCCollectionMode)99, true, false), "generation");
Reject(() => GC.Collect(0, (GCCollectionMode)99), "mode");
Reject(() => count(-1), "generation");
Console.WriteLine("GC collections, roots and argument validation passed");
