// Exercise the transition between local lists and the shared allocator,
// including the array header, alignment and interior-pointer padding.
const int workers = 8;
const int batches = 6;
var retained = new object?[workers][];
var allocations = new long[workers];
for (int batch = 0; batch < batches; ++batch)
{
    var threads = new Thread[workers];
    for (int i = 0; i < workers; ++i)
    {
        int worker = i;
        threads[i] = new Thread(() =>
        {
            var saved = new object[128];
            int index = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long requested = 0;
            for (int pass = 0; pass < 6; ++pass)
            {
                for (int size = 16; size <= 2112; size += 16)
                {
                    // The three sizes straddle a rounding boundary. Use both
                    // pointer-free and traced arrays in each worker.
                    int length = size + pass % 3 - 1;
                    var bytes = new byte[length];
                    var objects = new object?[length / IntPtr.Size];
                    requested += length + objects.Length * IntPtr.Size;
                    if (bytes[0] != 0 || bytes[^1] != 0 || objects[0] != null || objects[^1] != null)
                        throw new Exception("Uninitialized array");
                    bytes[0] = (byte)(worker + 1);
                    bytes[^1] = 190;
                    objects[^1] = bytes;
                    saved[index++ % saved.Length] = objects;
                }
            }
            allocations[worker] = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocations[worker] < requested) throw new Exception("Missing allocation requests");
            retained[worker] = saved;
        });
        threads[i].Start();
    }
    foreach (var thread in threads) thread.Join();
    GC.Collect();
    for (int i = 0; i < workers; ++i)
    {
        foreach (object? item in retained[i])
        {
            var array = (object?[])item!;
            var bytes = (byte[])array[^1]!;
            if (bytes[0] != i + 1 || bytes[^1] != 190 || array.Length != bytes.Length / IntPtr.Size)
                throw new Exception("Lost an object after its allocating thread exited");
        }
    }
}
Console.WriteLine("Allocation bands passed");
