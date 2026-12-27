using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

Console.WriteLine(Boot.Value);
Console.WriteLine(typeof(MetadataOnly).Name);
Console.WriteLine(typeof(Unused<>).Name);
Console.WriteLine(Call(new First()));
Console.WriteLine(Call(CreateLater()));
Console.WriteLine(Variant(new Names()));
IChoice<string> choice = new Names();
Console.WriteLine(choice.Label());
Console.WriteLine(Boxed(new ValueReader(41)));
IReadOnlyList<object> items = new[] { "array" };
Console.WriteLine(items[0]);

[MethodImpl(MethodImplOptions.NoInlining)]
static int Call(Reader reader) => reader.Number() + reader.Add<int>(7);

[MethodImpl(MethodImplOptions.NoInlining)]
static Reader CreateLater() => new Later();

[MethodImpl(MethodImplOptions.NoInlining)]
static object Variant(IChoice<object> value) => value.Read() + "/" + value.Pick(4);

[MethodImpl(MethodImplOptions.NoInlining)]
static int Boxed(IReadInt value) => value.Read();

static class Boot
{
    internal static int Value;
    [ModuleInitializer] internal static void Initialize() => Value = 101;
    [UnmanagedCallersOnly(EntryPoint = "dispatch_callback")]
    public static int Callback(int n) => n + 1;
}

abstract class Reader
{
    public abstract int Number();
    public abstract T Add<T>(T value);
    public virtual int Uncalled() => Sentinels.UnusedSlot();
}

sealed class First : Reader
{
    public override int Number() => 10;
    public override T Add<T>(T value) => value;
}

sealed class Later : Reader
{
    public override int Number() => 20;
    public override T Add<T>(T value) => value;
}

sealed class MetadataOnly : Reader
{
    public override int Number() => Sentinels.Unconstructed();
    public override T Add<T>(T value) => Sentinels.UnconstructedGeneric(value);
}

interface IChoice<out T>
{
    T Read();
    T Pick<U>(U value);
    string Label() => "default";
}

sealed class Names : IChoice<string>
{
    public string Read() => "name";
    public string Pick<U>(U value) => typeof(U).Name;
}

sealed class Unused<T> : IChoice<T>
{
    public T Read() => throw new Exception();
    public T Pick<U>(U value) => Sentinels.UnconstructedGeneric(default(T)!);
}

interface IReadInt { int Read(); }
readonly struct ValueReader(int value) : IReadInt { public int Read() => value; }

static class Sentinels
{
    public static int Unconstructed() => 101;
    public static int UnusedSlot() => 102;
    public static T UnconstructedGeneric<T>(T value) => value;
}
