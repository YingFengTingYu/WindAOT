using System;
using System.IO;
using System.Threading.Tasks;
static class Program
{
    static void Main()
    {
        using var s = new MemoryStream(new byte[] { 10, 20, 30, 40 });
        byte[] b = new byte[4];
        object state = new object();
        Func<byte[], AsyncCallback, object, IAsyncResult> one = (a,c,o) => s.BeginRead(a,0,1,c,o);
        Func<byte[], int, AsyncCallback, object, IAsyncResult> two = (a,i,c,o) => s.BeginRead(a,i,1,c,o);
        Func<byte[], int, int, AsyncCallback, object, IAsyncResult> three = s.BeginRead;
        var t1 = Task.Factory.FromAsync(one, s.EndRead, b, state);
        var t2 = Task.Factory.FromAsync(two, s.EndRead, b, 1, state, TaskCreationOptions.None);
        var t3 = Task<int>.Factory.FromAsync(three, s.EndRead, b, 2, 2, state);
        Console.WriteLine($"{t1.Result}:{t2.Result}:{t3.Result}:{ReferenceEquals(t3.AsyncState,state)}:{b[0]},{b[1]},{b[2]},{b[3]}");
        using var output = new MemoryStream();
        Task.Factory.FromAsync<byte[], int, int>(output.BeginWrite, output.EndWrite, b, 0, 4, state).GetAwaiter().GetResult();
        Console.WriteLine($"{output.Length}:{output.ToArray()[3]}");
        try { Task.Factory.FromAsync(three, s.EndRead, b, 0, 1, state, TaskCreationOptions.LongRunning); Console.WriteLine("unexpected"); }
        catch (ArgumentOutOfRangeException ex) { Console.WriteLine(ex.ParamName); }
    }
}
