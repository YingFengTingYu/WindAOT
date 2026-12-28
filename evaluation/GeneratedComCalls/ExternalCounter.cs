using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

// This pointer did not originate in a managed CCW.  ConvertToManaged must
// create an RCW, query it for ICounter, and dispatch to its generated DIM.
internal static unsafe class ExternalCounter
{
    private static int _queries;
    private static int _value = 51;
    private static int _refs = 1;
    private static nint _unsupported;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Query(nint self, Guid* iid, nint* result)
    {
        *result = 0;
        if (*iid == new Guid("6d184743-f5ec-419b-8364-482512c6aab2"))
        {
            if (self == _unsupported) return unchecked((int)0x80004002);
            _queries++;
        }
        else if (*iid != new Guid("00000000-0000-0000-c000-000000000046"))
            return unchecked((int)0x80004002);
        *result = self;
        Interlocked.Increment(ref _refs);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int AddRef(nint self) => Interlocked.Increment(ref _refs);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Release(nint self) => Interlocked.Decrement(ref _refs);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Read(nint self, int* result)
    {
        *result = _value;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Add(nint self, int delta)
    {
        _value += delta;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Fail(nint self, int* result)
    {
        *result = 0;
        return unchecked((int)0x80070057); // E_INVALIDARG
    }

    internal static void Verify()
    {
        // The RCW may be finalized at any time. Keep the test's native
        // identity and vtable alive for the lifetime of the process.
        var ptr = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(ExternalCounter), 8 * sizeof(nint));
        ptr[0] = (nint)(ptr + 1);
        ptr[1] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query;
        ptr[2] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&AddRef;
        ptr[3] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Release;
        ptr[4] = (nint)(delegate* unmanaged[Stdcall]<nint, int*, int>)&Read;
        ptr[5] = (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&Add;
        ptr[6] = (nint)(delegate* unmanaged[Stdcall]<nint, int*, int>)&Fail;
        ICounter? counter = ComInterfaceMarshaller<ICounter>.ConvertToManaged(ptr);
        if (counter is null || _queries != 1 || _refs <= 1)
            throw new Exception("RCW did not acquire ICounter");
        if (counter.Read() != 51)
            throw new Exception("RCW read");
        counter.Add(12);
        if (counter.Read() != 63 || _queries != 1)
            throw new Exception("RCW dispatch or cache");
        if (!ReferenceEquals(counter, ComInterfaceMarshaller<ICounter>.ConvertToManaged(ptr)))
            throw new Exception("RCW identity");
        try { _ = counter.Fail(); throw new Exception("Negative HRESULT accepted"); }
        catch (ArgumentException error) when (error.HResult == unchecked((int)0x80070057)) { }
        int before = _refs;
        void* forwarded = ComInterfaceMarshaller<ICounter>.ConvertToUnmanaged(counter);
        try
        {
            if (forwarded != ptr || _refs != before + 1)
                throw new Exception("RCW did not forward the original interface");
        }
        finally { ComInterfaceMarshaller<ICounter>.Free(forwarded); }
        if (_refs != before) throw new Exception("Unbalanced RCW reference");

        // This IUnknown uses the same vtable and wrapper type but rejects
        // ICounter. A cached positive answer for the first RCW cannot apply.
        ptr[7] = ptr[0];
        _unsupported = (nint)(ptr + 7);
        try
        {
            _ = ComInterfaceMarshaller<ICounter>.ConvertToManaged(ptr + 7);
            throw new Exception("E_NOINTERFACE accepted");
        }
        catch (InvalidCastException error) when (error.HResult == unchecked((int)0x80004002)) { }
        GC.KeepAlive(counter);
    }
}
