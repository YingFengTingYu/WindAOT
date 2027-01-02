using System.Runtime.CompilerServices;
static class Program {
    struct Record { public int I; public string? S; }
    [MethodImpl(MethodImplOptions.NoInlining)] static void Test(string label, Action allocate) {
        try { allocate(); Console.WriteLine(label+": no exception"); }
        catch (Exception e) { Console.WriteLine(label+": "+e.GetType().Name+": "+e.Message); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)] static void Main() {
        int n=Array.MaxLength+1;
        Test("bytes",()=>GC.KeepAlive(new byte[n]));
        Test("int",()=>GC.KeepAlive(new int[n]));
        Test("refs",()=>GC.KeepAlive(new object[n]));
        Test("struct",()=>GC.KeepAlive(new Record[n]));
        Test("uninitialized",()=>GC.KeepAlive(GC.AllocateUninitializedArray<byte>(n)));
        Test("stream",()=>new MemoryStream().Capacity=n);
        int neg=-1;
        Test("negative",()=>GC.KeepAlive(new byte[neg]));
        Console.WriteLine(new byte[3].Length);
    }
}
