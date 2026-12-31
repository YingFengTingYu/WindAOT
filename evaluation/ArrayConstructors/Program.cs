using System.Reflection;

static class Program
{
    static int checks;

    static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Failed array constructor check " + (checks + 1));
        ++checks;
    }

    static int Main()
    {
        Check(typeof(int[]).GetConstructors().Length == 1);
        Check(typeof(int[][][]).GetConstructors().Length == 3);
        Check(typeof(string[][,]).GetConstructors().Length == 1);
        Check(typeof(string[,][]).GetConstructors().Length == 2);
        Check(typeof(int[][]).GetConstructor(Type.EmptyTypes) == null);
        Check(typeof(int[][]).GetConstructor([typeof(int), typeof(int), typeof(int)]) == null);
        Check(typeof(int[]).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Length == 0);

        var vector = (int[])Activator.CreateInstance(typeof(int[]), (short)3)!;
        Check(vector.Length == 3 && vector[2] == 0);
        Type pair = typeof(string).MakeArrayType().MakeArrayType();
        var outer = (string[][])Activator.CreateInstance(pair, 4)!;
        Check(outer.GetType() == pair && outer.Length == 4 && outer[3] == null);
        var partial = (int[][][])Activator.CreateInstance(typeof(int[][][]), 2, 4)!;
        Check(partial[1].Length == 4 && partial[0][2] == null);
        var ctor = typeof(int[][][]).GetConstructor([typeof(int), typeof(int), typeof(int)])!;
        Check(ctor.DeclaringType == typeof(int[][][]) && ctor.GetParameters().Length == 3);
        var full = (int[][][])ctor.Invoke([2, 3, 4]);
        full[0][0][0] = 7;
        GC.Collect();
        Check(full[0][0][0] == 7 && full[0][1][0] == 0 && full[1][0][0] == 0);
        Check(full.Length == 2 && full[0].Length == 3 && full[1][2].Length == 4);
        var refs = (string[][])pair.GetConstructor([typeof(int), typeof(int)])!.Invoke([2, 1]);
        refs[1][0] = "ok";
        Check(refs[0][0] == null && refs[1][0] == "ok");
        var empty = (long[][])Activator.CreateInstance(typeof(long[][]), 0, 3)!;
        Check(empty.Length == 0);
        var md = (int[,])Activator.CreateInstance(typeof(int[,]), 2, 3)!;
        Check(md.GetLength(0) == 2 && md.GetLength(1) == 3);
        try { Activator.CreateInstance(typeof(int[]), 1, 2); Check(false); }
        catch (MissingMethodException) { Check(true); }
        try { Activator.CreateInstance(typeof(int[][]), 1, -1); Check(false); }
        catch (TargetInvocationException e) { Check(e.InnerException is OverflowException); }
        Console.WriteLine("Array constructors passed " + checks);
        return 100;
    }
}
