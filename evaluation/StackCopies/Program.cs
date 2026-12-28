using System.Runtime.CompilerServices;

sealed class Item(int value)
{
    public int Value = value;
}

static class CopyProbe
{
    private static int calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Add(int left, int right) => unchecked(left + right);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Fixed() => 42;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Mask(long left, long right) => (left ^ right) & left;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Next(int value)
    {
        calls++;
        return value + 7;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Discard() => _ = Next(9);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Change(ref int value) => value = 13;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int BeforeChange(int value) => value + Change(ref value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LocalChange(int value)
    {
        int local = Next(value);
        return local - Change(ref local);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Join(int value, bool change) => value + (change ? Change(ref value) : Next(value));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Assign(int value) => value - (value = Next(value)) + value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Pair(Item first, Item second) => first.Value - second.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Reassign(Item value) => Pair(value, value = new Item(9)) + value.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Narrow(byte small, sbyte negative) => small + negative;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Handler(int value)
    {
        try { return value + 6 / value; }
        catch (DivideByZeroException) { return -1; }
    }

    static void Main()
    {
        if (Add(int.MaxValue, 1) != int.MinValue || Fixed() != 42 || Mask(-1, 0x100000000) != ~0x100000000L)
            throw new Exception("Integer stack value changed.");
        Discard();
        if (calls != 1 || BeforeChange(5) != 18 || LocalChange(7) != 1 || Join(7, true) != 20
            || Join(7, false) != 21 || Assign(7) != 7 || calls != 4)
            throw new Exception("A stack snapshot or a side effect was lost.");
        if (Reassign(new Item(123)) != 123 || Narrow(255, -128) != 127 || Handler(0) != -1 || Handler(2) != 5)
            throw new Exception("A reference, narrow input or exception changed.");
        Console.WriteLine("stack copies passed");
    }
}
