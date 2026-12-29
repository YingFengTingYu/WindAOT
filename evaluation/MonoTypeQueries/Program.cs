using System.Reflection;
using System.Runtime.CompilerServices;

enum I1 : sbyte { High = sbyte.MinValue }
enum U1 : byte { High = 0x80 }
enum I2 : short { High = short.MinValue }
enum U2 : ushort { High = 0x8000 }
enum I4 : int { High = int.MinValue }
enum U4 : uint { High = 0x80000000 }
enum I8 : long { High = long.MinValue }
enum U8 : ulong { High = 0x8000000000000000 }
sealed class Box<T> { }

static class Program
{
    private interface IMarker { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Has(Enum value, Enum flag)
    {
        // Keep the callable body. A direct Enum.HasFlag call is lowered at the call site.
        Func<Enum, bool> test = value.HasFlag;
        return test(flag);
    }

    static void Check(Enum value, Enum absent, Type primitive)
    {
        if (!Has(value, value) || Has(value, absent)
            || Enum.GetUnderlyingType(value.GetType()) != primitive)
            throw new Exception("enum width or identity");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static TypeAttributes Read(Type type) => type.Attributes;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IntPtr Handle(Type type)
    {
        RuntimeTypeHandle handle = type.TypeHandle;
        if (handle.Value == IntPtr.Zero || Type.GetTypeFromHandle(handle) != type)
            throw new Exception("runtime type handle");
        return handle.Value;
    }

    static void Main()
    {
        Check(I1.High, (I1)1, typeof(sbyte));
        Check(U1.High, (U1)1, typeof(byte));
        Check(I2.High, (I2)1, typeof(short));
        Check(U2.High, (U2)1, typeof(ushort));
        Check(I4.High, (I4)1, typeof(int));
        Check(U4.High, (U4)1, typeof(uint));
        Check(I8.High, (I8)1, typeof(long));
        Check(U8.High, (U8)1, typeof(ulong));
        try { Has(I4.High, U4.High); throw new Exception("different types"); }
        catch (ArgumentException) { }
        try { Has(I4.High, null!); throw new Exception("null flag"); }
        catch (ArgumentNullException) { }

        const TypeAttributes marker = TypeAttributes.NestedPrivate | TypeAttributes.Abstract | TypeAttributes.Interface;
        if ((Read(typeof(IMarker)) & (TypeAttributes.VisibilityMask | TypeAttributes.Abstract | TypeAttributes.Interface)) != marker
            || !Read(typeof(Box<I4>)).HasFlag(TypeAttributes.Sealed)
            || Read(typeof(Box<U4>)) != Read(typeof(Box<I4>))
            || Handle(typeof(Box<I4>)) == Handle(typeof(Box<U4>))
            || Handle(typeof(I4)) == Handle(typeof(U4))
            || Handle(typeof(Box<I4>)) != Handle(new Box<I4>().GetType()))
            throw new Exception("type metadata");
        Console.WriteLine("MonoTypeQueries: OK");
    }
}
