// Even a checked caller observes wraparound and the post-add value.
int edge = int.MaxValue;
if (Interlocked.Increment(ref edge) != int.MinValue || edge != int.MinValue ||
    Interlocked.Decrement(ref edge) != int.MaxValue || edge != int.MaxValue ||
    Interlocked.Add(ref edge, int.MaxValue) != -2 || edge != -2 ||
    Interlocked.Add(ref edge, -7) != -9 || edge != -9)
    throw new Exception("Signed overflow or wrong return value");
uint unsigned = uint.MaxValue;
if (Interlocked.Increment(ref unsigned) != 0 || Interlocked.Add(ref unsigned, uint.MaxValue) != uint.MaxValue)
    throw new Exception("Unsigned overflow");

const int count = 8192;
var threads = new Thread[4];
var observed = new int[threads.Length * count];
int position = 0;
for (int i = 0; i < threads.Length; ++i)
{
    int offset = i * count;
    threads[i] = new Thread(() =>
    {
        for (int j = 0; j < count; ++j)
            observed[offset + j] = Interlocked.Add(ref position, 3);
    });
    threads[i].Start();
}
foreach (var worker in threads) worker.Join();
if (position != observed.Length * 3)
    throw new Exception("Lost update");
Array.Sort(observed);
for (int i = 0; i < observed.Length; ++i)
    if (observed[i] != (i + 1) * 3)
        throw new Exception("Missing or duplicated post-add value");
Console.WriteLine("Atomic counters passed");
