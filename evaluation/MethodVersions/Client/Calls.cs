using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

public static class Calls
{
    public static int Entered;

    public static int Compatible() => new Writer().Send(5);
    public static int Never() => new Writer().Removed(6);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Changed(bool take)
    {
        Entered++;
        try { return take ? new Writer().Send(default(Packet)) : -1; }
        catch (MissingMethodException) { return -2; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Removed<T>()
    {
        Entered++;
        return new Writer().Removed(3);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<Packet, int> Bind()
    {
        Entered++;
        return Writer.Format;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int TypeOnly()
    {
        Entered++;
        return typeof(Retired).Name.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Deleted(bool take)
    {
        Entered++;
        try
        {
            if (!take) return -1;
            var items = new Dictionary<string, Retired>();
            Writer writer = default;
            foreach (var item in items)
                writer.Gone(item.Value);
            return 0;
        }
        catch (TypeLoadException) { return -2; }
    }
}
