using System;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

static unsafe class Program
{
    class Parent;
    sealed class CastOnly;
    sealed class Open<T>;
    struct TokenArrayElement;
    sealed class Child : Parent;
    sealed class TokenOnly;
    sealed class Dead;
    sealed class Link;
    sealed class TakingAddress;
    struct Boxed;
    struct TokenStruct;
    struct ArrayStruct;
    sealed class Generic<T>;
    sealed class Atom;
    sealed class OtherAtom;

    [UnmanagedCallersOnly(EntryPoint = "Always")]
    static int Always() => 1;

    [UnmanagedCallersOnly(EntryPoint = "Sub", AssociatedSourceType = typeof(Child))]
    static int Sub() => 2;

    [UnmanagedCallersOnly(EntryPoint = "Super", AssociatedSourceType = typeof(Parent))]
    static int Super()
    {
        GC.KeepAlive(new Link());
        return 3;
    }

    [UnmanagedCallersOnly(EntryPoint = "Indirect", AssociatedSourceType = typeof(Link))]
    static int Indirect() => 4;

    [UnmanagedCallersOnly(EntryPoint = "Metadata", AssociatedSourceType = typeof(TokenOnly))]
    static int Metadata() => 5;

    [UnmanagedCallersOnly(EntryPoint = "Vector", AssociatedSourceType = typeof(TokenOnly[]))]
    static int Vector() => 6;

    [UnmanagedCallersOnly(EntryPoint = "Jagged", AssociatedSourceType = typeof(TokenOnly[][]))]
    static int Jagged() => 7;

    [UnmanagedCallersOnly(EntryPoint = "Matrix", AssociatedSourceType = typeof(TokenStruct[,]))]
    static int Matrix() => 8;

    [UnmanagedCallersOnly(EntryPoint = "DeadValueArray", AssociatedSourceType = typeof(TokenStruct[]))]
    static int DeadValueArray() => 9;

    [UnmanagedCallersOnly(EntryPoint = "LiveValueArray", AssociatedSourceType = typeof(ArrayStruct[]))]
    static int LiveValueArray() => 10;

    [UnmanagedCallersOnly(EntryPoint = "Box", AssociatedSourceType = typeof(Boxed))]
    static int Box() => 11;

    [UnmanagedCallersOnly(EntryPoint = "Unused", AssociatedSourceType = typeof(Dead))]
    static int Unused() => 12;

    [UnmanagedCallersOnly(EntryPoint = "UnusedArray", AssociatedSourceType = typeof(Dead[]))]
    static int UnusedArray() => 13;

    [UnmanagedCallersOnly(EntryPoint = "Direct", AssociatedSourceType = typeof(TakingAddress))]
    static int Direct() => 14;

    [UnmanagedCallersOnly(EntryPoint = "Same", AssociatedSourceType = typeof(Generic<Atom>))]
    static int Same() => 15;

    [UnmanagedCallersOnly(EntryPoint = "Other", AssociatedSourceType = typeof(Generic<OtherAtom>))]
    static int Other() => 16;

    [UnmanagedCallersOnly(EntryPoint = "OtherStruct", AssociatedSourceType = typeof(Generic<TokenStruct>))]
    static int OtherStruct() => 17;

    [UnmanagedCallersOnly(EntryPoint = "TokenValue", AssociatedSourceType = typeof(TokenStruct))]
    static int TokenValue() => 18;

    [UnmanagedCallersOnly(EntryPoint = "CastVector", AssociatedSourceType = typeof(CastOnly[]))]
    static int CastVector() => 19;

    [UnmanagedCallersOnly(EntryPoint = "TypeOpen", AssociatedSourceType = typeof(Open<>))]
    static int TypeOpen() => 20;

    [UnmanagedCallersOnly(EntryPoint = "TypeArray", AssociatedSourceType = typeof(TokenArrayElement[]))]
    static int TypeArray() => 21;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Check(object obj) => obj is CastOnly;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object AllocateBox() => new Boxed();

    static int Main()
    {
        GC.KeepAlive(new Child());
        GC.KeepAlive(typeof(TokenOnly));
        GC.KeepAlive(typeof(TokenStruct));
        GC.KeepAlive(new ArrayStruct[3]);
        var boxed = AllocateBox();
        if (boxed.GetType().Name.Length == 0) return 3;
        if (Check(boxed)) return 4;
        GC.KeepAlive(typeof(Open<>));
        GC.KeepAlive(typeof(TokenArrayElement[]));
        GC.KeepAlive(boxed);
        GC.KeepAlive(new Generic<Atom>());
        delegate* unmanaged<int> fn = &Direct;
        if (fn() != 14) return 1;
        var handle = NativeLibrary.GetMainProgramHandle();
        string[] names =
        [
            "Always", "Sub", "Super", "Indirect", "Metadata", "Vector", "Jagged",
            "Matrix", "DeadValueArray", "LiveValueArray", "Box", "Unused", "UnusedArray",
            "Direct", "Same", "Other", "OtherStruct", "TokenValue", "CastVector", "TypeOpen", "TypeArray"
        ];
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i];
            bool expected = name is not ("Metadata" or "DeadValueArray" or "Unused"
                or "UnusedArray" or "Other" or "OtherStruct" or "CastVector");
            if (NativeLibrary.TryGetExport(handle, name, out var address) != expected)
                throw new Exception("Unexpected export status for " + name);
            if (expected && ((delegate* unmanaged<int>)address)() != i + 1)
                throw new Exception("Incorrect return value for " + name);
        }
        return 100;
    }
}
