using System;
using System.Runtime.CompilerServices;

static class Program
{
    private static int starts;

    private sealed class Owner
    {
        private static short Number;
        private int value = 7;

        static Owner()
        {
            starts++;
            Number = -12;
        }

        public static short Read() => Number;
        public int Value => value;
    }

    private struct Storage
    {
        static Storage() => starts++;

        // Only the accessor refers to this slot.
#pragma warning disable CS0169
        private static object? item;
#pragma warning restore CS0169
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticField)]
    private static extern ref short Number(Owner? marker);

    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "item")]
    private static extern ref object? Location(Storage marker);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "value")]
    private static extern ref int Instance(Owner instance);

    static int Main()
    {
        if (starts != 0) return 1;
        ref short slot = ref Number(null);
        if (starts != 1 || slot != -12) return 2;
        slot = 301;
        if (Owner.Read() != 301) return 3;

        var owner = new Owner();
        Number(owner) = -6;
        Instance(owner) = 42;
        if (slot != -6 || owner.Value != 42 || starts != 1) return 4;

        ref object? storage = ref Location(default);
        if (storage != null || starts != 2) return 5;
        storage = owner;
        GC.Collect();
        if (Location(default) != owner || starts != 2) return 6;
        return 100;
    }
}
