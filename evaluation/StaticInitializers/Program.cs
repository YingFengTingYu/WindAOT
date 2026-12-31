using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;

static class Numbers
{
    public static long Min = long.MinValue;
    public static uint Flags = 0xfedcba98;
    public static sbyte Narrow = -17;
    public static float Single = 1.5f;
    public static double Zero = -0.0;
    public static string Name = Label();
    public static bool Interned = ReferenceEquals(Name, "field");
    public static int Count;
    [ThreadStatic] public static int PerThread;

    static Numbers() => Count = Sum(9);
    static string Label() => "field";
    static int Sum(int n)
    {
        int sum = 0;
        for (int i = 1; i <= n; i++)
            sum += i;
        return sum;
    }
}

static class Capabilities
{
    public static bool HasSse2 = Sse2.IsSupported;
    public static bool HasAvx2 = Avx2.IsSupported;
}

static class ExplicitlyReferenced
{
    public static int Value = 17;
}

static class DirectLookup
{
    public static int Value = 19;
}

sealed class Constructible
{
    public static int Instances;
    private Constructible() => Instances++;
}

static unsafe class Buffers
{
    public static int* Pointer = (int*)(-1);
    public static void* Alias = AsVoid(Pointer);
    public static int*[] Addresses = { (int*)0x123, (int*)0x456 };
    public static int*[] More = Addresses;
    public static int[] Left = { -7, 13 };
    public static int[] Right = { -7, 13 };
    public static ushort[] Words = { 0x1234, 0xfffe };
    static void* AsVoid(int* p) => p;
}

static class OutOfRange
{
    public static readonly int[] Data = new int[1];
    static OutOfRange() => Data[1] = 13;
}

static class Tables
{
    public enum Mode : short { Min = -2, Max = 32000 }
    public struct Record
    {
        public byte Tag;
        public long Value;
    }

    public static readonly short[] Deltas = { -500, -42, 12, 127, 300 };
    public static readonly int Sum = Deltas.Length + Deltas[0] + Deltas[4];
    public static readonly Mode[] Modes = { Mode.Max, Mode.Min };
    public static readonly Record[] Pairs = {
        new Record { Tag = 129, Value = long.MinValue },
        new Record { Value = 99 }
    };
}

static class WritesThread
{
    [ThreadStatic] public static int Count = 42;
}

static class Series
{
    public static readonly byte[] Data = SeriesBuilder.Create(16);
    public static readonly byte[] Alias = Data;
}

static class SeriesBuilder
{
    public static byte[] Create(int count)
    {
        byte[] data = new byte[count];
        Fill(data);
        return data;
    }

    static void Fill(byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(i * i + 1);
    }
}

static class DelayedSeries
{
    static class Builder
    {
        static Builder() => External.Effects++;
        public static byte[] Create() => new byte[] { 4, 9 };
    }
    public static readonly byte[] Data;
    static DelayedSeries() => Data = Builder.Create();
}

static class Callbacks
{
    public static readonly Func<int, int> Static = new Func<int, int>(Twice);
    public static readonly Func<int> Bound = CallbackTarget.Instance.Read;
    public static readonly Func<int> Again = CallbackTarget.Instance.Read;
    public static readonly Func<int> Lambda = () => 73;
    public static int Twice(int value) => value * 2;
}

sealed class CallbackTarget
{
    public static readonly CallbackTarget Instance = new CallbackTarget();
    public int Calls;
    public int Read() => ++Calls;
}

static class VirtualCallback
{
    public class Receiver
    {
        public virtual int Read() => 7;
    }
    public static readonly Receiver Instance = new Receiver();
    public static readonly Func<int> Call = Instance.Read;
}

static class LinkedCallbacks
{
    public static readonly Func<int> Read = Meter.Shared;
    public static readonly Func<Type> Inspect = ReadonlyValues.Inspect;
    public static readonly Func<Type> Direct = ReadonlyValues.Label.GetType;
}

sealed class Meter
{
    public static readonly Func<int> Shared = ReadonlyValues.Instance.Read;
    readonly int _count;
    public Meter(int count) => _count = count;
    public int Read() => _count;
}

static class ReadonlyValues
{
    public static readonly Meter Instance = new Meter(23);
    public static readonly string Label = "value";
    public static readonly Func<Type> Inspect = Label.GetType;
}

static class TriggerOwner
{
    public sealed class Trigger
    {
        static Trigger() => External.Effects++;
        public int Count = 4;
    }

    public static readonly Trigger Item;
    static TriggerOwner() => Item = new Trigger();
}

static class DerivedValues
{
    public static readonly int Count = Middle.Count + 1;
    public static readonly object Gate = Middle.Gate;
    public static readonly bool Same;
    static DerivedValues()
    {
        object other = Source.Gate;
        Same = ReferenceEquals(Gate, other) && ReferenceEquals(other, Source.Gate);
    }
}

static class Middle
{
    public static readonly int Count = Source.Count + 1;
    public static readonly object Gate = Source.Gate;
}

static class DirectComparison
{
    public static readonly int Count = Middle.Count + 1;
    public static readonly object Gate = Middle.Gate;
    public static readonly bool Same = ReferenceEquals(Gate, Source.Gate);
}

static class Source
{
    public static readonly int Count = 9;
    public static readonly object Gate = new();
}

static class CycleA
{
    public static readonly int Value;
    static CycleA() => Value = CycleB.Value + 1;
}

static class CycleB
{
    public static readonly int Value;
    static CycleB() => Value = CycleA.Value + 1;
}

static class LateRead
{
    public static readonly int Value;
    static LateRead() => Value = Source.Count + External.Effects;
}

static class Totals
{
    public struct Bucket
    {
        public int Count { get; set; }
        public double Weight { get; set; }
        public short Tag;
    }

    public static Bucket Left;
    public static Bucket Right;

    static ref Bucket Select(bool left)
    {
        if (left) return ref Left;
        return ref Right;
    }

    static void Update(ref Bucket value, int amount, double weight)
    {
        value.Count += amount;
        value.Weight = weight;
        value.Tag = -7;
    }

    static Totals()
    {
        ref Bucket current = ref Select(true);
        Update(ref current, 3, -2.5);
        Left.Count++;
        Update(ref Select(false), current.Count, 0.5);
        current.Tag++;
        Right.Count++;
    }
}

static class Decisions
{
    public static double Low = -1.25;
    public static float High = 0.5f;
    public static double Zero = 0.0;
    public static bool Valid;

    static Decisions()
    {
        try
        {
            if (Low >= 0 || High <= 0 || Zero != -0.0 || Low > 0 || High < 0)
                throw new InvalidOperationException();
            Valid = Low < Zero && High > 0;
        }
        catch (Exception)
        {
            Valid = false;
        }
    }
}

static class Caught
{
    public static int Index = 1;
    public static int Value;
    static Caught()
    {
        try { Value = (new int[1])[Index]; }
        catch (IndexOutOfRangeException) { Value = 23; }
    }
}

static class RequiresFinally
{
    public static int Value;
    static RequiresFinally()
    {
        try { Value = 1; }
        finally { Value++; }
    }
}

static class Tokens
{
    public static readonly object Left = new();
    public static readonly object Alias = Left;
    public static readonly object Right = new();
    public static readonly bool Same = ReferenceEquals(Left, Alias);
    public static readonly bool Different = !ReferenceEquals(Left, Right);
}

static class NeedsFinalizer
{
    public sealed class Tracked
    {
        ~Tracked() => External.Effects++;
    }

    public static object Token = new Tracked();
}

interface IReading { int Read(); }

static class Readings
{
    public sealed class Sample : IReading
    {
        public int Count;
        public readonly double Scale;
        public readonly float Sign;

        public Sample(int count, double scale, float sign)
        {
            Count = count;
            Scale = scale;
            Sign = sign;
        }

        public int Read() => Count;
    }

    public static readonly Sample First = new(42, 0.125, -0.0f);
    public static readonly Sample Alias = First;
    public static readonly Sample Other = new(42, 0.125, -0.0f);
}

static class NeedsReference
{
    public sealed class Box
    {
        public string Text;
        public Box(string text) => Text = text;
    }
    public static readonly Box Item = new("before");
}

static class NeedsSideEffect
{
    public sealed class Counter
    {
        public int Value;
        public Counter() => Value = ++External.Effects;
    }
    public static readonly Counter Item;
    static NeedsSideEffect() => Item = new Counter();
}

static class External
{
    public static int Effects;
}

static class Partial
{
    public static int Value;
    static Partial()
    {
        Value++;
        External.Effects++;
    }
}

sealed class DirectItem { }
sealed class ReflectedItem { }
sealed class InvokedItem { }

static class Cache<T>
{
    public static int Count = 7;
    public static T[] Items = new T[0];
}

static class DelayedCache<T>
{
    public static T[] Items = new T[0];
    public static int Count = ++External.Effects;
}

static class SpanValues
{
    public static int StackSum;
    public static char[] Text;
    public static char Letter;

    static SpanValues()
    {
        Span<int> stack = stackalloc int[5];
        Span<int> slice = stack.Slice(1, 3);
        slice[0] = -5;
        slice[slice.Length - 1] = 73;
        StackSum = stack[1] + stack[3];

        var data = new char[6];
        Span<char> all = data;
        Span<char> inner = all.Slice(2, 3);
        inner.Slice(1, 1)[0] = 'Z';
        Text = data;
        Letter = all[3];
    }
}

static class InvalidSlice
{
    public static int Value;
    static InvalidSlice()
    {
        Value = 17;
        Span<byte> bytes = stackalloc byte[3];
        Value = bytes.Slice(2, 2).Length;
    }
}

static class ReadOnlyValues
{
    static ReadOnlySpan<int> Numbers => new int[] { -7, 3, 10, 18 };
    static ReadOnlySpan<char> Text => "A\u2603Z";
    public static int Value;
    public static char Symbol;

    static ReadOnlyValues()
    {
        ReadOnlySpan<int> data = Numbers;
        Value = data[0] + data.Slice(1, 2)[1] + data.Length + Text.Length;
        Symbol = Text[1];
    }
}

static class InvalidReadOnlyIndex
{
    static ReadOnlySpan<int> Numbers => new int[] { 17, 23, 29, 33 };
    public static int Value;
    static InvalidReadOnlyIndex() => Value = Numbers[4];
}

static class EmptyReadOnlyIndex
{
    public static int Value;
    static EmptyReadOnlyIndex()
    {
        ReadOnlySpan<int> data = default;
        Value = data[0];
    }
}

[StructLayout(LayoutKind.Sequential)]
struct Packet
{
    public uint Number;
    public short First;
    public short Second;
}

struct Message
{
    public Packet Left;
    public Packet Right;
}

static class PacketSource
{
    public static ref readonly Packet Read()
    {
        ReadOnlySpan<byte> bytes = [0x11, 0x22, 0x33, 0x44, 1, 2, 0xFF, 0xFF];
        return ref Unsafe.As<byte, Packet>(ref MemoryMarshal.GetReference(bytes));
    }

    public static ref readonly Packet BadSlice()
    {
        ReadOnlySpan<byte> bytes = [1, 2, 3, 4, 5, 6, 7, 8];
        return ref Unsafe.As<byte, Packet>(ref MemoryMarshal.GetReference(bytes.Slice(9)));
    }
}

static class Packets
{
    public static Message Value = new Message { Left = PacketSource.Read(), Right = PacketSource.Read() };
}

static class InvalidPackets
{
    public static Message Value;
    static InvalidPackets() => Value = new Message { Left = PacketSource.Read(), Right = PacketSource.BadSlice() };
}

interface ILevel
{
    static virtual int Read() => 3;
    static virtual int Read(int value) => value * 2;
    static abstract int Scale(int value);
}

struct Level : ILevel
{
    static int ILevel.Read(int value) => value * 3;
    public static int Scale(int value) => value + 5;
}

struct DynamicLevel : ILevel
{
    public static int Scale(int value) => value + ++External.Effects;
}

static class Levels
{
    public static int Read<T>() where T : ILevel => T.Read() + T.Read(4) + T.Scale(3);
    public static int Value = Read<Level>();
}

static class LiveLevel
{
    public static int Value;
    static LiveLevel() => Value = Levels.Read<DynamicLevel>();
}

interface IStep
{
    int Change(int amount);
}

struct Step : IStep
{
    public int Value;
    int IStep.Change(int amount)
    {
        Value += amount;
        return Value * 2;
    }
}

struct LiveStep : IStep
{
    public int Value;
    public int Change(int amount)
    {
        Value += amount;
        return ++External.Effects;
    }
}

static class Steps
{
    public static int Apply<T>(ref T value, int amount) where T : IStep => value.Change(amount);
}

static class AppliedStep
{
    public static Step First;
    public static Step Last;
    public static int Sum;

    static AppliedStep()
    {
        Step step = default;
        int first = Steps.Apply(ref step, 4);
        First = step;
        Sum = first + Steps.Apply(ref step, 7);
        Last = step;
    }
}

static class AppliedLiveStep
{
    public static LiveStep Saved;
    public static int Result;

    static AppliedLiveStep()
    {
        LiveStep step = default;
        Result = Steps.Apply(ref step, 9);
        Saved = step;
    }
}

static class TypeFlags<T>
{
    public static bool Match = typeof(T) == typeof(short);
    public static bool Wide = typeof(T) == typeof(long);
}

static class TypeSource
{
    class Pair<T, U> { }
    public static readonly Type Number = typeof(short);
    public static readonly Type Definition = typeof(Pair<,>);
}

static unsafe class TypePredicates
{
    public static readonly Type Alias = TypeSource.Number;
    public static bool Match = TypeSource.Number == typeof(short);
    public static bool Value = typeof(double).IsValueType;
    public static bool Reference = typeof(object).IsValueType;
    public static bool Pointer = typeof(short*).IsValueType;
}

static class MutableType { public static Type Value = typeof(short); }
static class LateType
{
    public static bool Match;
    static LateType() => Match = MutableType.Value == typeof(short);
}

static unsafe class IntegerReads
{
    static sbyte Signed(byte value) => *(sbyte*)&value;
    static ushort Unsigned(short value) => *(ushort*)&value;
    static int Narrow(uint value) => *(int*)&value;
    static long Wide(ulong value) => *(long*)&value;

    public static sbyte ByteValue = Signed(0x80);
    public static ushort ShortValue = Unsigned(-2);
    public static int IntValue = Narrow(0x80000002U);
    public static long LongValue = Wide(0xC000000000000003UL);
    public static byte Local;

    static IntegerReads()
    {
        sbyte value = -5;
        Local = *(byte*)&value;
    }
}

static unsafe class LiveIntegerRead
{
    public static short Value;

    static short Read(ushort value)
    {
        short result = *(short*)&value;
        External.Effects++;
        return result;
    }

    static LiveIntegerRead() => Value = Read(0x8001);
}

static class BlockWrites
{
    public static byte Updated = 1;
    public static byte Untouched = 2;

    static BlockWrites()
    {
        Unsafe.InitBlockUnaligned(ref Updated, 0xFE, 1);
        Unsafe.InitBlock(ref Untouched, 0xFF, 0);
    }
}

static class FillLength { public static uint Count = 0; }
static class RuntimeBlockWrite
{
    public static byte Value = 3;
    static RuntimeBlockWrite() => Unsafe.InitBlockUnaligned(ref Value, 9, FillLength.Count);
}

static class NumericCasts
{
    static float Negative() => -130.75f;
    static double Positive() => 65536.75;
    static nint Native() => -129;
    static long Exact() => 16777217;

    public static sbyte Small = unchecked((sbyte)Negative());
    public static byte Zero = unchecked((byte)Negative());
    public static short Short = unchecked((short)Positive());
    public static ushort UnsignedShort = unchecked((ushort)Positive());
    public static int Truncated = unchecked((int)Negative());
    public static uint Unsigned = unchecked((uint)Negative());
    public static ulong UnsignedWide = unchecked((ulong)Negative());
    public static nint NativeValue = unchecked((nint)Negative());
    public static nuint UnsignedNative = unchecked((nuint)Negative());
    public static long Wide = (long)Native();
    public static float Rounded = (float)Exact();
    public static double ExactValue = (double)Exact();
    public static double NativeDouble = (double)Native();
}

static class NativeWidth
{
    static long Large() => 0x100000001;
    public static long Signed = (long)unchecked((nint)Large());
}

static class CheckedCast
{
    static double TooLarge() => 256.1;
    public static byte Value = checked((byte)TooLarge());
}

unsafe struct OperationTable
{
    public delegate*<int, int> First;
    public delegate*<int, int> Second;
}

static unsafe class Operations
{
    [FixedAddressValueType] public static readonly OperationTable Values = Build();

    public static int Change(int value) => value + 5;
    public static long Change(long value) => value - 5;
    static int Count(int value) => value + ++External.Effects;

    static OperationTable Build()
    {
        OperationTable table = default;
        table.First = &Change;
        table.Second = &Count;
        return table;
    }
}

static unsafe class ClearedOperations
{
    [FixedAddressValueType] public static readonly OperationTable Values;
    static ClearedOperations()
    {
        Values.First = &Operations.Change;
        Values.Second = &Operations.Change;
        Values.First = default;
    }
}

static unsafe class NumericAddress
{
    public static readonly OperationTable Values;
    static NumericAddress() => Values.First = (delegate*<int, int>)0x101;
}

unsafe struct ExtendedOperations
{
    public delegate*<int, int> First;
    public delegate*<int, int> Second;
    public delegate*<int, int> Third;
}

static unsafe class MoreOperations
{
    [FixedAddressValueType] public static readonly ExtendedOperations Values;
    public static nint Address() => (nint)Unsafe.AsPointer(ref Unsafe.AsRef(in Values));

    static MoreOperations()
    {
        Values.Second = &Operations.Change;
        Values.Third = &Operations.Change;
        *(OperationTable*)Unsafe.AsPointer(ref Values) = Operations.Values;
    }
}

static unsafe class CopiedOperations
{
    [FixedAddressValueType] public static readonly ExtendedOperations Values;

    static CopiedOperations()
    {
        *(ExtendedOperations*)Unsafe.AsPointer(ref Values) = *(ExtendedOperations*)MoreOperations.Address();
        Values.First = default;
    }
}

static unsafe class FixedData
{
    [FixedAddressValueType] public static readonly int First = 42;
    [FixedAddressValueType] public static readonly int Second = 42;
    public static nint A() => (nint)Unsafe.AsPointer(ref Unsafe.AsRef(in First));
    public static nint B() => (nint)Unsafe.AsPointer(ref Unsafe.AsRef(in Second));
}

static class Addresses
{
    public static bool Same = FixedData.A() == FixedData.A();
    public static bool Different = FixedData.A() == FixedData.B();
}

static unsafe class LiveAddress
{
    [FixedAddressValueType] static readonly int Value;
    static LiveAddress() => Value = ++External.Effects;
    public static nint Get() => (nint)Unsafe.AsPointer(ref Unsafe.AsRef(in Value));
}

static class AddressDependency
{
    public static readonly bool Same;
    static AddressDependency() => Same = LiveAddress.Get() == LiveAddress.Get();
}

unsafe struct NativeOperations
{
    public delegate* unmanaged<int, int> Platform;
    public delegate* unmanaged[Cdecl]<int, int> C;
    public delegate* unmanaged[Stdcall]<int, int> Standard;
    public delegate* unmanaged[MemberFunction]<void*, uint*, Guid**, int> Member;
}

static unsafe class NativeCallbacks
{
    [FixedAddressValueType] public static readonly NativeOperations Values;

    static NativeCallbacks()
    {
        Values.Platform = &Platform;
        Values.C = &C;
        Values.Standard = &Standard;
        Values.Member = &Member;
    }

    [UnmanagedCallersOnly]
    public static int Platform(int n) => n + 1;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int C(int n) => n + 2;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    public static int Standard(int n) => n + 3;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvMemberFunction)])]
    public static int Member(void* context, uint* count, Guid** data)
    {
        *count += 4;
        return context != null && data != null && *data == null ? (int)*count : -1;
    }
}

static unsafe class ReinterpretedCallback
{
    public static readonly NativeOperations Values;
    static ReinterpretedCallback()
    {
        // Preserve the address but never invoke through a different ABI.
        Values.Standard = (delegate* unmanaged[Stdcall]<int, int>)(delegate* unmanaged[Cdecl]<int, int>)&NativeCallbacks.C;
    }
}

struct InterfaceEntries
{
    public ComWrappers.ComInterfaceEntry Left;
    public ComWrappers.ComInterfaceEntry Right;
}

static unsafe class PublishedEntries
{
    [FixedAddressValueType] public static InterfaceEntries Values = default;

    static PublishedEntries()
    {
        Values.Left.IID = new Guid(-1, -2, -3, 4, 5, 6, 7, 8, 9, 10, 11);
        Values.Left.Vtable = MoreOperations.Address();
        Values.Right.IID = new Guid(0xFEDCBA98u, 0x9876, 0x8888, 1, 2, 3, 4, 5, 6, 7, 8);
        Values.Right.Vtable = (nint)Unsafe.AsPointer(ref Unsafe.AsRef(in Operations.Values));
    }
}

static class LiteralEntry
{
    public static InterfaceEntries Values = default;
    static LiteralEntry() => Values.Left.Vtable = 0x111;
}

static class FloatingComparisons
{
    public static readonly bool Equal, Different, Less, Greater, LessOrEqual, GreaterOrEqual, Zero, Infinity;
    public static readonly int Branches;

    static double Widen(float value) => value;
    static int Paths(double a, double b)
    {
        if (a < b) return 1;
        if (a > b) return 2;
        if (a <= b) return 3;
        if (a >= b) return 4;
        if (a == b) return 5;
        return 6;
    }

    static FloatingComparisons()
    {
        double x = Widen(float.NaN);
        Equal = x == double.NaN;
        Different = double.NaN != x;
        Less = x < 0;
        Greater = 0 > x;
        LessOrEqual = 0 <= x;
        GreaterOrEqual = x >= 0;
        Zero = Widen(-0.0f) == 0;
        Infinity = Widen(float.NegativeInfinity) < double.PositiveInfinity;
        Branches = Paths(x, 0) + Paths(0, x) + Paths(x, x);
    }
}

static class UnorderedSideEffect
{
    public static int Value;
    static double Read() => double.NaN;
    static UnorderedSideEffect()
    {
        if (Read() <= 0) Value = -1;
        else Value = ++External.Effects;
    }
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object ReadCache<T>() => Cache<T>.Items;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type FieldItem() => typeof(ReflectedItem);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type MethodItem() => typeof(InvokedItem);

    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL3050")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool CheckCaches(bool lazy)
    {
        var items = (DirectItem[])ReadCache<DirectItem>();
        if ((GC.GetGeneration(items) == int.MaxValue) == lazy || items.Length != 0
            || !ReferenceEquals(items, Cache<DirectItem>.Items) || Cache<DirectItem>.Count++ != 7)
            return false;
        var type = typeof(Cache<>).MakeGenericType(FieldItem());
        var field = type.GetField("Items");
        var reflected = field.GetValue(null);
        var method = typeof(Program).GetMethod(nameof(ReadCache)).MakeGenericMethod(MethodItem());
        var invoked = method.Invoke(null, null);
        return GC.GetGeneration(reflected) != int.MaxValue && GC.GetGeneration(invoked) != int.MaxValue
            && reflected.GetType().GetElementType() == FieldItem() && invoked.GetType().GetElementType() == MethodItem()
            && ReferenceEquals(reflected, field.GetValue(null)) && ReferenceEquals(invoked, method.Invoke(null, null))
            && (int)type.GetField("Count").GetValue(null) == 7 && Cache<DirectItem>.Count == 8
            && GC.GetGeneration(items.Clone()) != int.MaxValue
            && GC.GetGeneration(DelayedCache<DirectItem>.Items) != int.MaxValue
            && DelayedCache<DirectItem>.Count == 10 && External.Effects == 10;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(IReading reading) => reading.Read();

    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2070")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool HasConstructor(Type type) => type.GetConstructor(BindingFlags.Static | BindingFlags.NonPublic,
        null, Type.EmptyTypes, null) != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Create([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicConstructors)] Type type)
        => type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(null);

    static unsafe int Main(string[] args)
    {
        bool lazy = args.Length == 1 && args[0] == "lazy";
        if (HasConstructor(typeof(Numbers)) != lazy) return 1;
        if (Numbers.Min != long.MinValue || Numbers.Flags != 0xfedcba98 || Numbers.Narrow != -17
            || Numbers.Single != 1.5f || BitConverter.DoubleToInt64Bits(Numbers.Zero) != long.MinValue)
            return 2;
        if (!ReferenceEquals(Numbers.Name, "field") || !Numbers.Interned || Numbers.Count != 45
            || Numbers.PerThread != 0) return 3;
        Numbers.PerThread = 5;
        Numbers.Count++;
        if (Numbers.PerThread != 5 || Numbers.Count != 46
            || (int)typeof(Numbers).GetField("Count").GetValue(null) != 46) return 4;
        if (HasConstructor(typeof(Capabilities)) != lazy || Capabilities.HasSse2 != Sse2.IsSupported
            || Capabilities.HasAvx2 != Avx2.IsSupported) return 5;
        if (!HasConstructor(typeof(WritesThread)) || WritesThread.Count != 42) return 6;
        if (!HasConstructor(typeof(Partial)) || External.Effects != 0) return 7;
        if (Partial.Value != 1 || External.Effects != 1) return 8;
        ExplicitlyReferenced.Value++;
        RuntimeHelpers.RunClassConstructor(typeof(ExplicitlyReferenced).TypeHandle);
        RuntimeHelpers.RunClassConstructor(typeof(ExplicitlyReferenced).TypeHandle);
        if (!HasConstructor(typeof(ExplicitlyReferenced)) || ExplicitlyReferenced.Value != 18) return 9;
        if (DirectLookup.Value != 19 || typeof(DirectLookup).GetConstructor(BindingFlags.Static | BindingFlags.NonPublic,
            null, Type.EmptyTypes, null) == null) return 47;
        if (Create(typeof(Constructible)) is not Constructible || Constructible.Instances != 1) return 48;
        if (HasConstructor(typeof(Buffers)) != lazy || Buffers.Pointer != (int*)(-1)
            || Buffers.Alias != Buffers.Pointer || Buffers.Addresses.Length != 2
            || Buffers.Addresses.GetType() != typeof(int*[]) || Buffers.Addresses[0] != (int*)0x123
            || Buffers.Addresses[1] != (int*)0x456) return 10;
        Buffers.Addresses[0] = (int*)42;
        if (!ReferenceEquals(Buffers.More, Buffers.Addresses) || Buffers.More[0] != (int*)42
            || ReferenceEquals(Buffers.Left, Buffers.Right) || Buffers.Left[0] != -7 || Buffers.Right[1] != 13
            || Buffers.Words[0] != 0x1234 || Buffers.Words[1] != 0xfffe) return 11;
        if (!HasConstructor(typeof(OutOfRange))) return 12;
        try
        {
            _ = OutOfRange.Data[0];
            return 13;
        }
        catch (TypeInitializationException) { }
        if (HasConstructor(typeof(Tables)) != lazy || Tables.Deltas[1] != -42 || Tables.Sum != -195
            || Tables.Modes.GetType() != typeof(Tables.Mode[]) || Tables.Modes[0] != Tables.Mode.Max
            || Tables.Modes[1] != Tables.Mode.Min) return 14;
        if (Tables.Pairs.GetType() != typeof(Tables.Record[]) || Tables.Pairs[0].Tag != 129
            || Tables.Pairs[0].Value != long.MinValue || Tables.Pairs[1].Tag != 0
            || Tables.Pairs[1].Value != 99) return 15;
        if (HasConstructor(typeof(Tokens)) != lazy || Tokens.Left.GetType() != typeof(object)
            || !Tokens.Same || !Tokens.Different || !ReferenceEquals(Tokens.Left, Tokens.Alias)
            || ReferenceEquals(Tokens.Left, Tokens.Right)) return 16;
        if (!HasConstructor(typeof(NeedsFinalizer)) || NeedsFinalizer.Token.GetType() != typeof(NeedsFinalizer.Tracked))
            return 17;
        if (HasConstructor(typeof(Readings)) != lazy || Readings.First.GetType() != typeof(Readings.Sample)
            || Read(Readings.First) != 42 || Readings.First.Scale != 0.125
            || BitConverter.SingleToInt32Bits(Readings.First.Sign) != int.MinValue) return 18;
        Readings.Alias.Count++;
        if (Read(Readings.First) != 43 || Read(Readings.Other) != 42) return 19;
        if (!HasConstructor(typeof(NeedsReference)) || NeedsReference.Item.Text != "before") return 20;
        NeedsReference.Item.Text = "after";
        if (NeedsReference.Item.Text != "after" || !HasConstructor(typeof(NeedsSideEffect))
            || External.Effects != 1 || NeedsSideEffect.Item.Value != 2 || External.Effects != 2) return 21;
        if (HasConstructor(typeof(Decisions)) != lazy || !Decisions.Valid) return 22;
        if (!HasConstructor(typeof(Caught)) || Caught.Value != 23) return 23;
        if (!HasConstructor(typeof(RequiresFinally)) || RequiresFinally.Value != 2) return 24;
        if (HasConstructor(typeof(Totals)) != lazy || Totals.Left.Count != 4 || Totals.Left.Weight != -2.5
            || Totals.Right.Count != 5 || Totals.Right.Weight != 0.5
            || Totals.Left.Tag != -6 || Totals.Right.Tag != -7) return 25;
        // The short-circuit expression emits a two-object bne.un branch.
        // NativeAOT folds ceq below but leaves this constructor lazy.
        if (!HasConstructor(typeof(DerivedValues)) || !DerivedValues.Same || DerivedValues.Count != 11
            || HasConstructor(typeof(Middle)) != lazy || HasConstructor(typeof(Source)) != lazy
            || !ReferenceEquals(DerivedValues.Gate, Source.Gate)) return 26;
        if (!HasConstructor(typeof(CycleA)) || !HasConstructor(typeof(CycleB))
            || CycleA.Value != 2 || CycleB.Value != 1) return 27;
        if (!HasConstructor(typeof(LateRead))) return 28;
        External.Effects = 7;
        if (LateRead.Value != 16) return 29;
        if (HasConstructor(typeof(DirectComparison)) != lazy || !DirectComparison.Same
            || DirectComparison.Count != 11 || !ReferenceEquals(DirectComparison.Gate, Source.Gate)) return 30;
        if (HasConstructor(typeof(Callbacks)) != lazy || CallbackTarget.Instance.Calls != 0) return 31;
        var direct = new Func<int, int>(Callbacks.Twice);
        if (Callbacks.Static.Target != null || !Callbacks.Static.Equals(direct)
            || Callbacks.Static.Method != direct.Method || Callbacks.Static.Method.Name != nameof(Callbacks.Twice)
            || Callbacks.Static(5) != 10) return 32;
        var bound = new Func<int>(CallbackTarget.Instance.Read);
        if (!ReferenceEquals(Callbacks.Bound.Target, CallbackTarget.Instance)
            || !Callbacks.Bound.Equals(bound) || !Callbacks.Bound.Equals(Callbacks.Again)
            || ReferenceEquals(Callbacks.Bound, Callbacks.Again) || Callbacks.Bound.Method != bound.Method
            || Callbacks.Bound.Method.Name != nameof(CallbackTarget.Read)) return 33;
        if (Callbacks.Bound() != 1 || bound() != 2 || Callbacks.Again() != 3 || Callbacks.Lambda() != 73)
            return 34;
        if (!HasConstructor(typeof(VirtualCallback)) || VirtualCallback.Call() != 7) return 35;
        if (HasConstructor(typeof(LinkedCallbacks)) != lazy || LinkedCallbacks.Read() != 23
            || !ReferenceEquals(LinkedCallbacks.Read.Target, ReadonlyValues.Instance)
            || !ReferenceEquals(LinkedCallbacks.Read, Meter.Shared)) return 36;
        if (!ReferenceEquals(LinkedCallbacks.Inspect, ReadonlyValues.Inspect)
            || !ReferenceEquals(LinkedCallbacks.Direct.Target, ReadonlyValues.Label)
            || !LinkedCallbacks.Direct.Equals(LinkedCallbacks.Inspect)
            || LinkedCallbacks.Inspect() != typeof(string) || LinkedCallbacks.Direct() != typeof(string))
            return 37;
        if (!HasConstructor(typeof(TriggerOwner)) || External.Effects != 7
            || TriggerOwner.Item.Count != 4 || External.Effects != 8) return 38;
        if (HasConstructor(typeof(Series)) != lazy || Series.Data.Length != 16
            || !ReferenceEquals(Series.Data, Series.Alias)) return 39;
        for (int i = 0; i < Series.Data.Length; i++)
            if (Series.Data[i] != i * i + 1) return 40;
        if (!HasConstructor(typeof(DelayedSeries)) || External.Effects != 8
            || DelayedSeries.Data[1] != 9 || External.Effects != 9) return 41;
        var deltas = Tables.Deltas;
        if ((GC.GetGeneration(deltas) == int.MaxValue) == lazy
            || (GC.GetGeneration(Buffers.Left) == int.MaxValue) == lazy
            || (GC.GetGeneration(Tables.Pairs) == int.MaxValue) == lazy) return 42;
        var copy = (short[])deltas.Clone();
        if (ReferenceEquals(copy, deltas) || GC.GetGeneration(copy) == int.MaxValue
            || copy[0] != -500 || copy[4] != 300) return 43;
        var weak = new WeakReference(deltas);
        var pin = GCHandle.Alloc(deltas, GCHandleType.Pinned);
        try
        {
            lock (deltas)
            {
                fixed (short* data = deltas)
                {
                    if ((IntPtr)data != pin.AddrOfPinnedObject()) return 44;
                    data[0] = 37;
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    if (!ReferenceEquals(weak.Target, deltas) || (GC.GetGeneration(weak) == int.MaxValue) == lazy
                        || Tables.Deltas[0] != 37 || copy[0] != -500 || (IntPtr)data != pin.AddrOfPinnedObject())
                        return 45;
                }
            }
        }
        finally { pin.Free(); }
        if (!CheckCaches(lazy)) return 46;
        if (HasConstructor(typeof(SpanValues)) != lazy || SpanValues.StackSum != 68
            || SpanValues.Letter != 'Z' || SpanValues.Text[3] != 'Z' || SpanValues.Text[2] != 0)
            return 49;
        if (!HasConstructor(typeof(InvalidSlice))) return 50;
        try
        {
            _ = InvalidSlice.Value;
            return 51;
        }
        catch (TypeInitializationException) { }
        if (HasConstructor(typeof(ReadOnlyValues)) != lazy || ReadOnlyValues.Value != 10
            || ReadOnlyValues.Symbol != '\u2603') return 52;
        if (!HasConstructor(typeof(InvalidReadOnlyIndex)) || !HasConstructor(typeof(EmptyReadOnlyIndex))) return 53;
        try
        {
            _ = InvalidReadOnlyIndex.Value;
            return 54;
        }
        catch (TypeInitializationException) { }
        try
        {
            _ = EmptyReadOnlyIndex.Value;
            return 55;
        }
        catch (TypeInitializationException) { }
        if (HasConstructor(typeof(Packets)) != lazy || Packets.Value.Left.Number !=
                (BitConverter.IsLittleEndian ? 0x44332211u : 0x11223344u)
            || Packets.Value.Right.First != (BitConverter.IsLittleEndian ? 0x0201 : 0x0102)
            || Packets.Value.Right.Second != -1) return 56;
        Packets.Value.Left.Number = 0;
        if (Packets.Value.Right.Number == 0 || !HasConstructor(typeof(InvalidPackets))) return 57;
        try
        {
            _ = InvalidPackets.Value;
            return 58;
        }
        catch (TypeInitializationException) { }
        if (HasConstructor(typeof(Levels)) != lazy || Levels.Value != 23) return 59;
        if (!HasConstructor(typeof(LiveLevel)) || External.Effects != 10 || LiveLevel.Value != 25
            || External.Effects != 11) return 60;
        if (HasConstructor(typeof(AppliedStep)) != lazy || AppliedStep.Sum != 30
            || AppliedStep.First.Value != 4 || AppliedStep.Last.Value != 11) return 61;
        if (!HasConstructor(typeof(AppliedLiveStep)) || External.Effects != 11 || AppliedLiveStep.Result != 12
            || External.Effects != 12 || AppliedLiveStep.Saved.Value != 9) return 62;
        if (HasConstructor(typeof(TypeFlags<short>)) != lazy || !TypeFlags<short>.Match || TypeFlags<short>.Wide
            || HasConstructor(typeof(TypeFlags<long>)) != lazy || TypeFlags<long>.Match || !TypeFlags<long>.Wide)
            return 63;
        if (HasConstructor(typeof(TypeSource)) != lazy || HasConstructor(typeof(TypePredicates)) != lazy
            || !ReferenceEquals(TypeSource.Number, typeof(short)) || !ReferenceEquals(TypePredicates.Alias, TypeSource.Number)
            || !TypePredicates.Match || !TypePredicates.Value || TypePredicates.Reference || TypePredicates.Pointer
            || TypeSource.Definition.Name != "Pair`2") return 64;
        MutableType.Value = typeof(byte);
        if (!HasConstructor(typeof(LateType)) || LateType.Match) return 65;
        if (HasConstructor(typeof(IntegerReads)) != lazy || IntegerReads.ByteValue != -128
            || IntegerReads.ShortValue != 65534 || IntegerReads.IntValue != int.MinValue + 2
            || IntegerReads.LongValue != -0x3FFFFFFFFFFFFFFDL || IntegerReads.Local != 251) return 66;
        if (!HasConstructor(typeof(LiveIntegerRead)) || External.Effects != 12
            || LiveIntegerRead.Value != -32767 || External.Effects != 13) return 67;
        if (HasConstructor(typeof(BlockWrites)) != lazy || BlockWrites.Updated != 0xFE || BlockWrites.Untouched != 2)
            return 68;
        FillLength.Count = 1;
        if (!HasConstructor(typeof(RuntimeBlockWrite)) || RuntimeBlockWrite.Value != 9) return 69;
        if (HasConstructor(typeof(NumericCasts)) != lazy || NumericCasts.Small != -128 || NumericCasts.Zero != 0
            || NumericCasts.Short != 32767 || NumericCasts.UnsignedShort != 65535
            || NumericCasts.Truncated != -130 || NumericCasts.Unsigned != 0 || NumericCasts.UnsignedWide != 0
            || NumericCasts.NativeValue != -130 || NumericCasts.UnsignedNative != 0 || NumericCasts.Wide != -129
            || NumericCasts.Rounded != 16777216f || NumericCasts.ExactValue != 16777217d
            || NumericCasts.NativeDouble != -129d) return 70;
        if (NativeWidth.Signed != (IntPtr.Size == 8 ? 0x100000001L : 1L)) return 71;
        if (!HasConstructor(typeof(CheckedCast))) return 72;
        try
        {
            _ = CheckedCast.Value;
            return 73;
        }
        catch (TypeInitializationException ex) when (ex.InnerException is OverflowException) { }
        if (HasConstructor(typeof(Operations)) != lazy || External.Effects != 13
            || (nuint)Operations.Values.First != (nuint)(delegate*<int, int>)&Operations.Change
            || Operations.Values.First(4) != 9 || Operations.Values.Second(7) != 21 || External.Effects != 14)
            return 74;
        if (HasConstructor(typeof(ClearedOperations)) != lazy || ClearedOperations.Values.First != null
            || ClearedOperations.Values.Second(12) != 17) return 75;
        if (!HasConstructor(typeof(NumericAddress)) || (nuint)NumericAddress.Values.First != 0x101) return 76;
        if (HasConstructor(typeof(MoreOperations)) != lazy || MoreOperations.Values.First(2) != 7
            || (nuint)MoreOperations.Values.Second != (nuint)Operations.Values.Second
            || MoreOperations.Values.Third(3) != 8) return 77;
        if (HasConstructor(typeof(CopiedOperations)) != lazy || CopiedOperations.Values.First != null
            || MoreOperations.Values.First(4) != 9 || CopiedOperations.Values.Second(10) != 25
            || CopiedOperations.Values.Third(5) != 10 || External.Effects != 15) return 78;
        if (HasConstructor(typeof(Addresses)) != lazy || !Addresses.Same || Addresses.Different
            || FixedData.A() != FixedData.A() || FixedData.A() == FixedData.B()) return 79;
        if (!HasConstructor(typeof(AddressDependency)) || External.Effects != 15
            || !AddressDependency.Same || External.Effects != 16) return 80;
        if (HasConstructor(typeof(NativeCallbacks)) != lazy
            || (nuint)NativeCallbacks.Values.Platform != (nuint)(delegate* unmanaged<int, int>)&NativeCallbacks.Platform
            || (nuint)NativeCallbacks.Values.C != (nuint)(delegate* unmanaged[Cdecl]<int, int>)&NativeCallbacks.C
            || (nuint)NativeCallbacks.Values.Standard != (nuint)(delegate* unmanaged[Stdcall]<int, int>)&NativeCallbacks.Standard
            || (nuint)NativeCallbacks.Values.Member != (nuint)(delegate* unmanaged[MemberFunction]<void*, uint*, Guid**, int>)&NativeCallbacks.Member)
            return 81;
        Guid* guidAddress = null;
        for (int i = 0; i < 2048; i++)
        {
            uint count = (uint)i;
            if (NativeCallbacks.Values.Platform(i) != i + 1 || NativeCallbacks.Values.C(i) != i + 2
                || NativeCallbacks.Values.Standard(i) != i + 3
                || NativeCallbacks.Values.Member(&count, &count, &guidAddress) != i + 4 || count != i + 4) return 82;
        }
        if ((nuint)ReinterpretedCallback.Values.Standard != (nuint)NativeCallbacks.Values.C) return 83;
        if (HasConstructor(typeof(CopiedUnknown)) != lazy || HasConstructor(typeof(UnknownMethods)) != lazy)
            return 84;
        var methods = CopiedUnknown.Values;
        ComWrappers.GetIUnknownImpl(out nint query, out nint addRef, out nint release);
        if (query == 0 || addRef == 0 || release == 0 || (nint)methods.Query != query
            || (nint)methods.Add != addRef || (nint)methods.Release != release
            || (nint)UnknownMethods.Values.Query != query) return 85;
        if (HasConstructor(typeof(PublishedEntries)) != lazy
            || PublishedEntries.Values.Left.IID != new Guid("ffffffff-fffe-fffd-0405-060708090a0b")
            || PublishedEntries.Values.Right.IID != new Guid("fedcba98-9876-8888-0102-030405060708")
            || PublishedEntries.Values.Left.Vtable != MoreOperations.Address()
            || PublishedEntries.Values.Right.Vtable != (nint)Unsafe.AsPointer(ref Unsafe.AsRef(in Operations.Values))
            || ((ExtendedOperations*)PublishedEntries.Values.Left.Vtable)->Third(7) != 12) return 86;
        if (!HasConstructor(typeof(LiteralEntry)) || LiteralEntry.Values.Left.Vtable != 0x111) return 87;
        if (HasConstructor(typeof(FloatingComparisons)) != lazy || FloatingComparisons.Equal
            || !FloatingComparisons.Different || FloatingComparisons.Less || FloatingComparisons.Greater
            || FloatingComparisons.LessOrEqual || FloatingComparisons.GreaterOrEqual || !FloatingComparisons.Zero
            || !FloatingComparisons.Infinity || FloatingComparisons.Branches != 18) return 88;
        if (!HasConstructor(typeof(UnorderedSideEffect)) || External.Effects != 16
            || UnorderedSideEffect.Value != 17 || External.Effects != 17) return 89;
        return 100;
    }
}
