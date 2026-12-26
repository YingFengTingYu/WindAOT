using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

unsafe
{
    var value = new Provider(15);
    var ptr = ComInterfaceMarshaller<IInput>.ConvertToUnmanaged(value);
    var table = *(nint**)ptr;
    var read = (delegate* unmanaged<void*, int, int*, int>)table[3];
    int result = 0;
    Console.WriteLine(read(ptr, 21, &result));
    Console.WriteLine(result);
    var query = (delegate* unmanaged<void*, Guid*, void**, int>)table[0];
    var id = new Guid("16297791-0BCE-4F52-A106-5AF727474391");
    void* other = null;
    Console.WriteLine(query(ptr, &id, &other));
    Marshal.Release((nint)ptr);
    GC.Collect();
    var second = (delegate* unmanaged<void*, int*, int>)(*(nint**)other)[3];
    Console.WriteLine(second(other, &result));
    Console.WriteLine(result);
    Marshal.Release((nint)other);
}
[GeneratedComInterface, Guid("83DD8C98-4A25-46B7-B151-51061A79DAD4")]
internal partial interface IInput
{
    [PreserveSig] int Read(int argument, out int result);
}
[GeneratedComInterface, Guid("16297791-0BCE-4F52-A106-5AF727474391")]
internal partial interface ISecond
{
    [PreserveSig] int Read(out int result);
}
[GeneratedComClass]
internal partial class Provider(int value) : IInput, ISecond
{
    int IInput.Read(int argument, out int result) { result = value + argument; return 0; }
    int ISecond.Read(out int result) { result = value * 2; return 0; }
}
