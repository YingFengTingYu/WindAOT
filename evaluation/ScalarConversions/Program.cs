using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(Func<int> conversion)
    {
        try { Console.WriteLine(conversion()); }
        catch (ArgumentNullException e) { Console.WriteLine("null " + e.ParamName); }
        catch (ArgumentOutOfRangeException e) { Console.WriteLine("range " + e.ParamName); }
        catch (ArgumentException e) { Console.WriteLine("invalid " + e.ParamName); }
    }

    static void Main()
    {
        Check(() => char.ConvertToUtf32('\ud801', '\udc00'));
        Check(() => char.ConvertToUtf32('a', '\udc00'));
        Check(() => char.ConvertToUtf32('\ud801', 'x'));
        Check(() => char.ConvertToUtf32('a', 'b'));
        Check(() => char.ConvertToUtf32("x\ud801\udc28", 1));
        Check(() => char.ConvertToUtf32("x\ud801\udc28", 2));
        Check(() => char.ConvertToUtf32("\ud801", 0));
        Check(() => char.ConvertToUtf32("\ud801x", 0));
        Check(() => char.ConvertToUtf32(null!, 0));
        Check(() => char.ConvertToUtf32("a", 1));
        Check(() => char.ConvertToUtf32("a", -1));
        Check(() => char.ConvertFromUtf32(0).Length);
        Check(() => char.ConvertFromUtf32(0xffff)[0]);
        Check(() => char.ConvertFromUtf32(0x10ffff)[1]);
        Check(() => char.ConvertFromUtf32(-1).Length);
        Check(() => char.ConvertFromUtf32(0xd800).Length);
        Check(() => char.ConvertFromUtf32(0xdfff).Length);
        Check(() => char.ConvertFromUtf32(0x110000).Length);
    }
}
