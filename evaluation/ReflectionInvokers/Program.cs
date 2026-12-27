using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ReflectionInvokers;

public sealed class Cell(int id)
{
    public readonly int Id = id;
}

public readonly struct Packet(Cell item, int count)
{
    public readonly Cell Item = item;
    public readonly int Count = count;
}

public sealed class Worker
{
    public readonly int Seed;

    private static void Collect()
    {
        int before = GC.CollectionCount(0);
        GC.Collect();
        if (GC.CollectionCount(0) <= before)
            throw new Exception("The collector did not complete a cycle.");
    }

    public Worker(Cell input, ref Cell other, Packet packet, ref int count, out Cell result, bool fail)
    {
        Seed = Apply(input, ref other, packet, ref count, out result, fail);
    }

    public Packet Update(Cell input, ref Cell other, Packet packet, ref int count, out Cell result, bool fail)
    {
        int change = Apply(input, ref other, packet, ref count, out result, fail);
        return new Packet(result, Seed + change);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Apply(Cell input, ref Cell other, Packet packet, ref int count, out Cell result, bool fail)
    {
        Collect();
        count += packet.Count;
        other = new Cell(other.Id + input.Id);
        result = new Cell(packet.Item.Id + count);
        Collect();
        if (fail) throw new InvalidOperationException("target threw");
        return other.Id + result.Id;
    }

    public static int Sum(Cell first, int second, Cell third, int fourth, Packet last)
    {
        Collect();
        return first.Id + second + third.Id + fourth + last.Count + last.Item.Id;
    }

    public static int Alias(object?[] source, Cell input, ref Packet packet, ref Cell other, out Cell result)
    {
        source[1] = new Cell(-1);
        source[2] = null;
        source[3] = null;
        Collect();
        other = new Cell(input.Id + packet.Item.Id);
        packet = new Packet(new Cell(other.Id + 1), packet.Count + 2);
        result = new Cell(packet.Item.Id + packet.Count);
        Collect();
        return other.Id + result.Id;
    }

    public static int Optional(int a, int b, int c, int d, int e = 99) => a + b + c + d + e;
    public static object? Identity(object? input = null) => input;
    public static int Increment(ref int input) => ++input;
    public static T Open<T>(T value) => value;
}

public sealed class Small(int value)
{
    public readonly int Value = value;
    public int Read() => Value;
    public int Sum(int a, int b, int c, int d) => Value + a + b + c + d;
}

internal static class Program
{
    private static object?[] Arguments(bool fail = false) =>
        ["start", new Cell(3), new Cell(7), new Packet(new Cell(11), 5), 17, null, fail, "end"];

    private static void Print(object?[] values)
    {
        GC.Collect();
        Console.WriteLine(((Cell)values[2]!).Id);
        Console.WriteLine((int)values[4]!);
        Console.WriteLine(((Cell?)values[5])?.Id ?? -1);
        Console.WriteLine((string?)values[0] == "start" && (string?)values[7] == "end");
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        var ctor = ConstructorInvoker.Create(typeof(Worker).GetConstructors()[0]);
        var update = MethodInvoker.Create(typeof(Worker).GetMethod(nameof(Worker.Update))!);
        var sum = MethodInvoker.Create(typeof(Worker).GetMethod(nameof(Worker.Sum))!);
        GC.Collect();
        Console.WriteLine(ctor.GetType().Name);
        Console.WriteLine(update.GetType().Name);
        object?[] args = Arguments();
        var worker = (Worker)ctor.Invoke(args.AsSpan(1, 6));
        Console.WriteLine(worker.Seed);
        Print(args);
        var answer = (Packet)update.Invoke(worker, args.AsSpan(1, 6))!;
        Console.WriteLine(answer.Count);
        Console.WriteLine(answer.Item.Id);
        Print(args);
        object?[] numbers = [new Cell(1), 2, new Cell(3), 4, new Packet(new Cell(5), 6)];
        Console.WriteLine((int)sum.Invoke(null, numbers.AsSpan())!);

        args = Arguments(true);
        try { ctor.Invoke(args.AsSpan(1, 6)); }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        Print(args);
        try { update.Invoke(worker, args.AsSpan(1, 6)); }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        Print(args);

        try { update.Invoke(null, args.AsSpan(1, 6)); }
        catch (TargetException) { Console.WriteLine("missing target"); }
        try { update.Invoke(new Cell(1), args.AsSpan(1, 6)); }
        catch (TargetException) { Console.WriteLine("wrong target"); }
        try { update.Invoke(worker, args.AsSpan(1, 5)); }
        catch (TargetParameterCountException) { Console.WriteLine("wrong method count"); }
        try { ctor.Invoke(args.AsSpan(1, 5)); }
        catch (TargetParameterCountException) { Console.WriteLine("wrong constructor count"); }
        args[4] = "wrong";
        try { update.Invoke(worker, args.AsSpan(1, 6)); }
        catch (ArgumentException) { Console.WriteLine("wrong method argument"); }
        try { ctor.Invoke(args.AsSpan(1, 6)); }
        catch (ArgumentException) { Console.WriteLine("wrong constructor argument"); }
        try { MethodInvoker.Create(typeof(Worker).GetMethod(nameof(Worker.Open))!).Invoke(null, 5); }
        catch (InvalidOperationException) { Console.WriteLine("open generic"); }
        try { MethodInvoker.Create(null!); }
        catch (ArgumentNullException e) { Console.WriteLine(e.ParamName); }
        try { ConstructorInvoker.Create(null!); }
        catch (ArgumentNullException e) { Console.WriteLine(e.ParamName); }

        var alias = MethodInvoker.Create(typeof(Worker).GetMethod(nameof(Worker.Alias))!);
        object?[] aliased = [null, new Cell(1), new Packet(new Cell(2), 4), new Cell(3), null];
        aliased[0] = aliased;
        Console.WriteLine((int)alias.Invoke(null, aliased.AsSpan())!);
        Console.WriteLine(((Cell)aliased[1]!).Id);
        Console.WriteLine(((Packet)aliased[2]!).Item.Id);
        Console.WriteLine(((Cell)aliased[3]!).Id);
        Console.WriteLine(((Cell)aliased[4]!).Id);

        var optional = typeof(Worker).GetMethod(nameof(Worker.Optional))!;
        object?[] missing = [1, 2, 3, 4, Type.Missing];
        try { MethodInvoker.Create(optional).Invoke(null, missing.AsSpan()); }
        catch (ArgumentException) { Console.WriteLine("missing is an argument"); }
        Console.WriteLine(ReferenceEquals(missing[4], Type.Missing));
        Console.WriteLine((int)optional.Invoke(null, missing)!);
        Console.WriteLine((int)missing[4]!);
        var identity = MethodInvoker.Create(typeof(Worker).GetMethod(nameof(Worker.Identity))!);
        Console.WriteLine(ReferenceEquals(identity.Invoke(null, Type.Missing), Type.Missing));
        var increment = MethodInvoker.Create(typeof(Worker).GetMethod(nameof(Worker.Increment))!);
        Console.WriteLine((int)increment.Invoke(null, 8)!);
        object?[] shortArgs = [null];
        Console.WriteLine((int)increment.Invoke(null, shortArgs.AsSpan())!);
        Console.WriteLine((int)shortArgs[0]!);

        var smallCtor = typeof(Small).GetConstructors()[0];
        var small = (Small)ConstructorInvoker.Create(smallCtor).Invoke(6);
        Console.WriteLine((int)MethodInvoker.Create(typeof(Small).GetMethod(nameof(Small.Read))!).Invoke(small)!);
        Console.WriteLine((int)MethodInvoker.Create(typeof(Small).GetMethod(nameof(Small.Sum))!).Invoke(small, 1, 2, 3, 4)!);
        var initialize = MethodInvoker.Create(smallCtor);
        Console.WriteLine(initialize.Invoke(small, 48) == null);
        Console.WriteLine(small.Value);
        try { initialize.Invoke(null, 5); }
        catch (TargetException) { Console.WriteLine("missing constructor receiver"); }

        try { typeof(Worker).GetConstructors()[0].Invoke(Arguments(true).AsSpan(1, 6).ToArray()); }
        catch (TargetInvocationException e) { Console.WriteLine(e.InnerException!.Message); }
        try { typeof(Worker).GetMethod(nameof(Worker.Update))!.Invoke(worker, Arguments(true).AsSpan(1, 6).ToArray()); }
        catch (TargetInvocationException e) { Console.WriteLine(e.InnerException!.Message); }
    }
}
