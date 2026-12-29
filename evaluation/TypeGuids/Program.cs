using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

[Guid("647c694b-8a07-4c38-9db1-8950a23790d2")]
class Tagged { }

[Guid("E85B357B-AEB2-49F0-8C3C-E032458DBAEA")]
struct TaggedValue { }

[Guid("42F90354-EB08-4735-A54F-7B453B1ABA72")]
interface ITagged { }

[Guid("BF477C39-1CDE-4DEA-B0DC-DBE17F813219")]
class Generic<T> { }

[Guid("84D0132B-75AD-44C8-BBE6-E979BEA087D8")]
class OpenOnly<T> { }

class Outer<T>
{
    [Guid("12180F58-8478-45C6-B6AF-8C0A6A138F57")]
    public struct Nested { }
}

[Guid("00000000-0000-0000-0000-000000000000")]
class Zero { }

class Plain<T> { }
class Derived : Tagged { }
class Other { }
enum Choices { First, Second }

sealed class Wrapper : TypeDelegator
{
    public Wrapper() : base(typeof(Tagged)) { }
    public override Guid GUID => new Guid("a04127db-6fe6-4712-9a78-099022784fea");
}

class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Guid Read(Type type) => type.GUID;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Guid ReadOf<T>() => typeof(T).GUID;

    static void Check(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException(test);
        Console.WriteLine(test);
    }

    static unsafe void Main()
    {
        var tagged = new Guid("647c694b-8a07-4c38-9db1-8950a23790d2");
        var value = new Guid("e85b357b-aeb2-49f0-8c3c-e032458dbaea");
        var contract = new Guid("42f90354-eb08-4735-a54f-7b453b1aba72");
        var generic = new Guid("bf477c39-1cde-4dea-b0dc-dbe17f813219");

        Check(Read(new Tagged().GetType()) == tagged && ReadOf<Tagged>() == tagged, "class");
        Check(ReadOf<TaggedValue>() == value && ReadOf<ITagged>() == contract, "struct and interface");
        Check(Marshal.GenerateGuidForType(typeof(TaggedValue)) == value, "Marshal.GenerateGuidForType");
        Check(Read(typeof(System.Collections.IEnumerable)) == new Guid("496b0abe-cdee-11d3-88e8-00902754c43a"),
            "framework attribute");
        Check(Read(typeof(Generic<>)) == generic && ReadOf<Generic<int>>() == generic
            && ReadOf<Generic<string>>() == generic, "constructed and open");
        Check(Read(typeof(OpenOnly<>)) == new Guid("84d0132b-75ad-44c8-bbe6-e979bea087d8"), "open only");
        Check(ReadOf<Outer<Tagged>.Nested>() == new Guid("12180f58-8478-45c6-b6af-8c0a6a138f57"),
            "nested in constructed type");
        Check(Read(new TypeDelegator(typeof(Tagged))) == tagged
            && Read(new Wrapper()) == new Guid("a04127db-6fe6-4712-9a78-099022784fea"), "virtual dispatch");

        var property = typeof(Type).GetProperty(nameof(Type.GUID))!;
        Check((Guid)property.GetValue(typeof(Tagged))! == tagged
            && (Guid)property.GetMethod!.Invoke(new Wrapper(), null)! == Read(new Wrapper()), "reflected getter");

        Check(Read(typeof(Generic<>).GetGenericArguments()[0]) == Guid.Empty, "formal type parameter");
        Check(ReadOf<Tagged[]>() == Guid.Empty && ReadOf<int[,]>() == Guid.Empty, "arrays");
        Check(Read(typeof(int*)) == Guid.Empty && Read(typeof(int).MakeByRefType()) == Guid.Empty
            && Read(typeof(delegate*<int, int>)) == Guid.Empty, "signature types");

        // CoreCLR generates a name-based ID even for an explicit all-zero
        // attribute. NativeAOT preserves that attribute verbatim.
        var zero = ReadOf<Zero>();
        var derived = ReadOf<Derived>();
        Check(derived.Version == 4 ? zero == Guid.Empty : derived.Version == 3 && zero.Version == 3,
            "explicit zero");
        Check(derived != Guid.Empty && derived != tagged && derived == Read(new Derived().GetType())
            && derived != ReadOf<Other>(), "no attribute inheritance");
        var plain = ReadOf<Plain<string>>();
        Check(plain != Guid.Empty && plain == ReadOf<Plain<int>>() && plain == Read(typeof(Plain<>)),
            "definition cache");
        Check(ReadOf<Choices>() != Guid.Empty && ReadOf<int>() != Guid.Empty && Read(typeof(void)) != Guid.Empty,
            "named types");

        Guid worker = default;
        var thread = new Thread(() => worker = ReadOf<Tuple<Tagged>>());
        thread.Start();
        var local = ReadOf<Tuple<Other>>();
        thread.Join();
        Check(local != Guid.Empty && worker == local, "thread-safe publication");

        try { Read(null!); throw new InvalidOperationException("null"); }
        catch (NullReferenceException) { Console.WriteLine("null receiver"); }
    }
}
