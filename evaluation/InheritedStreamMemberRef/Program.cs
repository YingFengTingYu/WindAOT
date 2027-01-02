using System.Threading;
using var stream = new LengthCheckStream();
object state = new object();
using var ready = new ManualResetEventSlim(false);
bool callbackState = false;
IAsyncResult write = stream.BeginWrite(new byte[]{11,22,33}, 0, 3, ar => { callbackState = ReferenceEquals(ar.AsyncState,state); ready.Set(); }, state);
stream.EndWrite(write);
if (!ready.Wait(5000)) throw new Exception("BeginWrite callback missing");
Console.WriteLine($"{stream.WriteCount}|{stream.Length}|{ReferenceEquals(write.AsyncState,state)}|{callbackState}");
stream.Position=0;
var bytes = new byte[3];
IAsyncResult read = stream.BeginRead(bytes,0,3,null,state);
int count=stream.EndRead(read);
Console.WriteLine($"{stream.ReadCount}|{count}|{string.Join(',',bytes)}|{ReferenceEquals(read.AsyncState,state)}");
class LengthCheckStream : MemoryStream
{
    public int WriteCount, ReadCount;
    public override IAsyncResult BeginWrite(byte[] buffer,int offset,int count,AsyncCallback? callback,object? state)
    {
        WriteCount++;
        return base.BeginWrite(buffer,offset,count,callback,state);
    }
    public override IAsyncResult BeginRead(byte[] buffer,int offset,int count,AsyncCallback? callback,object? state)
    {
        ReadCount++;
        return base.BeginRead(buffer,offset,count,callback,state);
    }
}
