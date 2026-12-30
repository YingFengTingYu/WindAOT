// Stock .NET11 SslStream, independent in-memory reference. Test fixture only.
using System;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
sealed class Duplex : Stream {
    readonly ChannelReader<byte[]> input;readonly ChannelWriter<byte[]> output;
    byte[]? current;int consumed;
    public Duplex(ChannelReader<byte[]> a,ChannelWriter<byte[]> b){input=a;output=b;}
    public static (Duplex,Duplex) Create(){
        var a=Channel.CreateUnbounded<byte[]>();var b=Channel.CreateUnbounded<byte[]>();
        return(new Duplex(a.Reader,b.Writer),new Duplex(b.Reader,a.Writer));
    }
    public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override Task FlushAsync(CancellationToken ct)=>Task.CompletedTask;public override void Flush(){}
    public override long Seek(long o,SeekOrigin p)=>throw new NotSupportedException();
    public override void SetLength(long l)=>throw new NotSupportedException();
    public override int Read(byte[] b,int o,int n)=>ReadAsync(b.AsMemory(o,n)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] b,int o,int n)=>WriteAsync(b.AsMemory(o,n)).AsTask().GetAwaiter().GetResult();
    public override async ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default){
        if(b.Length==0)return 0;
        if(current==null||consumed==current.Length){
            current=null;while(await input.WaitToReadAsync(ct))if(input.TryRead(out current)){consumed=0;break;}
            if(current==null)return 0;
        }
        int n=Math.Min(Math.Min(b.Length,current.Length-consumed),17);current.AsMemory(consumed,n).CopyTo(b);consumed+=n;return n;
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken ct=default){
        for(int at=0;at<b.Length;){int n=Math.Min(23,b.Length-at);await output.WriteAsync(b.Slice(at,n).ToArray(),ct);at+=n;}
    }
    public void EndTransport()=>output.TryComplete();
    protected override void Dispose(bool d){if(d)EndTransport();base.Dispose(d);}
}
static class TlsServerReference{
    static int checks;
    static void Check(bool ok,string text){if(!ok)throw new Exception("FAIL "+text);Console.WriteLine("PASS CoreCLR "+text);checks++;}
    static async Task Run(string f,string key,SslProtocols proto,bool missing=false,bool wrongHostname=false,bool truncate=false){
        using var cert=X509Certificate2.CreateFromPemFile(Path.Combine(f,key+".pem"),Path.Combine(f,key+".key"));
        using var root=X509CertificateLoader.LoadCertificateFromFile(Path.Combine(f,"root.der"));
        using var inter=X509CertificateLoader.LoadCertificateFromFile(Path.Combine(f,"inter.der"));
        var additional=new X509Certificate2Collection();if(!missing)additional.Add(inter);
        var context=SslStreamCertificateContext.Create(cert,additional,offline:true);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));var ct=timeout.Token;
        var(a,b)=Duplex.Create();using var client=new SslStream(a);using var server=new SslStream(b);
        var policy=new X509ChainPolicy{TrustMode=X509ChainTrustMode.CustomRootTrust,RevocationMode=X509RevocationMode.NoCheck,DisableCertificateDownloads=true,VerificationFlags=X509VerificationFlags.NoFlag};policy.CustomTrustStore.Add(root);
        var s=server.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificateContext=context,EnabledSslProtocols=proto,ClientCertificateRequired=false},ct);
        var c=client.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=wrongHostname?"wrong.example.test":"portable.example.test",CertificateChainPolicy=policy,EnabledSslProtocols=proto},ct);
        if(missing||wrongHostname){
            bool rejected=false;try{await c;}catch(AuthenticationException){rejected=true;}
            Check(rejected,missing?"missing transmitted intermediate rejected":"wrong hostname rejected");a.EndTransport();
            try{await s;}catch(AuthenticationException){}catch(IOException){}catch(OperationCanceledException){}
            return;
        }
        await Task.WhenAll(c,s);
        Check(client.IsAuthenticated&&server.IsAuthenticated&&server.SslProtocol==proto&&!server.IsMutuallyAuthenticated&&server.RemoteCertificate==null,"server negotiated "+key+" "+proto+"; no client authentication");
        Console.WriteLine($"CORECLR NEGOTIATED {key} {server.SslProtocol} {server.NegotiatedCipherSuite}");
        if(truncate){
            a.EndTransport();
            try{Console.WriteLine($"CORECLR abrupt server EOF {proto}: read returned {await server.ReadAsync(new byte[1],ct)}");}
            catch(IOException ex){Console.WriteLine($"CORECLR abrupt server EOF {proto}: {ex.GetType().Name}");}
            return;
        }
        byte[] data=Enumerable.Range(0,5000).Select(i=>(byte)(i*29)).ToArray(),recv=new byte[data.Length];
        await client.WriteAsync(data,ct);await server.ReadExactlyAsync(recv,ct);
        Check(data.AsSpan().SequenceEqual(recv),"server reads segmented application data "+key+" "+proto);
        await server.WriteAsync(data,ct);await client.ReadExactlyAsync(recv,ct);
        Check(data.AsSpan().SequenceEqual(recv),"server writes segmented application data "+key+" "+proto);
        await server.ShutdownAsync();Check(await client.ReadAsync(new byte[1],ct)==0,"server initiated close_notify "+key+" "+proto);
    }
    static async Task<int> Main(string[] args){
        if(args.Length!=1)return 2;
        await Run(args[0],"leaf",SslProtocols.Tls12,missing:true);
        await Run(args[0],"leaf",SslProtocols.Tls12,wrongHostname:true);
        foreach(var key in new[]{"leaf","ec"})foreach(var proto in new[]{SslProtocols.Tls12,SslProtocols.Tls13})
            await Run(args[0],key,proto);
        await Run(args[0],"leaf",SslProtocols.Tls13,truncate:true);
        Console.WriteLine($"Stock CoreCLR SslStream server: {checks} checks, one abrupt EOF observation");return 0;
    }
}
