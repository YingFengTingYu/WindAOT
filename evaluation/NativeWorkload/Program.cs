using System.Runtime.CompilerServices;

// One deterministic workload for the JIT, NativeAOT and the generated C++.
// Keep the results externally observable, including allocations and dispatch.
var cells = new Cell[4096];
var live = new Frame?[256];
var index = new Dictionary<int, int>();
Stage[] stages = [new Stage<string>(11), new Stage<object>(29), new Stage<long>(47), new Stage<Cell>(73)];
for (int i = 0; i < cells.Length; ++i)
{
    cells[i] = new Cell(i * 37, i * 19);
    index[i] = (i * 23) & 4095;
}
uint state = 0x5a17bc9d;
for (int round = 0; round < 8192; round++)
{
    for (int i = 0; i < cells.Length; ++i)
    {
        int key = (int)(state & 4095);
        ref var cell = ref cells[index[key]];
        var stage = stages[i & 3];
        state = (i & 4) == 0 ? stage.Step<int>(ref cell, state) : stage.Step<string>(ref cell, state);
        if ((i & 63) == 0)
            live[(round + (i >> 6)) & 255] = new Frame(state, cell);
    }
    if ((round & 2047) == 2047) Console.WriteLine(state);
}
GC.Collect();
uint check = 0;
foreach (var frame in live)
    check = unchecked((check * 31) ^ frame!.State ^ (uint)frame.Value.X);
Console.WriteLine(check);
foreach (var stage in stages) Console.WriteLine(stage.Count);

struct Cell(int x, int y)
{
    internal int X = x, Y = y;
}

sealed class Frame(uint state, Cell value)
{
    internal readonly uint State = state;
    internal readonly Cell Value = value;
}

abstract class Stage
{
    public int Count;
    public abstract uint Step<T>(ref Cell item, uint value);
}

sealed class Stage<TOwner>(int seed) : Stage
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override uint Step<T>(ref Cell item, uint value)
    {
        Count++;
        int delta = typeof(T).IsValueType ? seed : -seed;
        item.X = (item.X + delta + (int)(value & 255)) & 65535;
        item.Y = (item.Y + item.X + (typeof(TOwner).IsValueType ? 17 : 41)) & 65535;
        return unchecked((value * 1664525u + 1013904223u) ^ (uint)(item.X | item.Y << 16));
    }
}
