using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

[GeneratedComInterface]
[Guid("6d184743-f5ec-419b-8364-482512c6aab2")]
internal partial interface ICounter
{
    int Read();
    void Add(int value);
    int Fail();
}

[GeneratedComClass]
internal sealed partial class Counter : ICounter
{
    private int _value = 41;
    public int Read() => _value;
    public void Add(int value) => _value += value;
    public int Fail() => throw new InvalidOperationException("Managed callback");
}

static unsafe class Program
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static nint Query(nint self, Guid iid)
    {
        int hr = Marshal.QueryInterface(self, in iid, out nint result);
        Check(hr == 0 && result != 0, "Generated interface missing");
        return result;
    }

    private static void UseCounter(nint ptr, Counter value)
    {
        nint typed = Query(ptr, new Guid("6d184743-f5ec-419b-8364-482512c6aab2"));
        try
        {
            nint unknown = Query(ptr, new Guid("00000000-0000-0000-c000-000000000046"));
            try
            {
                // Missing interface metadata can leave the marshaller with
                // a bare IUnknown. Never read a fourth slot on that pointer.
                Check(typed == ptr && typed != unknown, "Wrong generated interface");
                Check(ComWrappers.TryGetObject(unknown, out object? unwrapped)
                    && ReferenceEquals(value, unwrapped), "Incorrect COM identity");
            }
            finally { Marshal.Release(unknown); }

            var table = *(nint**)typed;
            Check(table != null && table[3] != 0 && table[4] != 0 && table[5] != 0, "Missing method slots");
            var read = (delegate* unmanaged[Stdcall]<nint, int*, int>)table[3];
            var add = (delegate* unmanaged[Stdcall]<nint, int, int>)table[4];
            var fail = (delegate* unmanaged[Stdcall]<nint, int*, int>)table[5];
            int result;
            Check(read(typed, &result) == 0 && result == 41, "Read");
            Check(add(typed, 17) == 0 && value.Read() == 58, "Add");
            Check(read(typed, &result) == 0 && result == 58, "Read after write");
            Check(fail(typed, &result) == new InvalidOperationException().HResult, "Exception HRESULT");
        }
        finally { Marshal.Release(typed); }
    }

    static int Main(string[] args)
    {
        if (args.Length != 0)
        {
            Check(args.Length == 1 && args[0] == "--instances", "Unexpected mode");
            try
            {
                DynamicValue.Verify();
                Console.WriteLine("Instance-specific dynamic interfaces passed");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }
        }
        ComWrappers.GetIUnknownImpl(out nint query, out nint add, out nint release);
        Check(query != 0 && add != 0 && release != 0, "Missing IUnknown callbacks");
        Check(Marshal.GetHRForException(null) == 0, "Null HRESULT");
        var value = new Counter();
        void* ptr = ComInterfaceMarshaller<ICounter>.ConvertToUnmanaged(value);
        Check(ptr != null, "Null interface pointer");
        try
        {
            UseCounter((nint)ptr, value);
            Check(ReferenceEquals(value, ComInterfaceMarshaller<ICounter>.ConvertToManaged(ptr)),
                "Interface failed to unwrap");
        }
        finally { ComInterfaceMarshaller<ICounter>.Free(ptr); }
        GC.KeepAlive(value);
        ExternalCounter.Verify();
        Console.WriteLine("Generated COM interface, binding and HRESULT passed");
        return 0;
    }
}
