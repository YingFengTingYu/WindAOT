// Real cross-provider wire interoperability via anonymous process pipes.
// Own disposable native peer only; no third-party connection.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
sealed class PipeDuplex : Stream
{
    readonly Stream input,output;
    public PipeDuplex(Stream read,Stream write){input=read;output=write;}
    public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush()=>output.Flush();
    public override Task FlushAsync(CancellationToken ct)=>output.FlushAsync(ct);
    public override int Read(byte[] b,int o,int n)=>ReadAsync(b.AsMemory(o,n)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] b,int o,int n)=>WriteAsync(b.AsMemory(o,n)).AsTask().GetAwaiter().GetResult();
    public override ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default)=>input.ReadAsync(b[..Math.Min(b.Length,17)],ct);
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken ct=default){
        for(int at=0;at<b.Length;){int n=Math.Min(23,b.Length-at);await output.WriteAsync(b.Slice(at,n),ct);at+=n;}
        await output.FlushAsync(ct);
    }
    public override long Seek(long o,SeekOrigin p)=>throw new NotSupportedException();
    public override void SetLength(long n)=>throw new NotSupportedException();
    protected override void Dispose(bool d){if(d){output.Dispose();input.Dispose();}base.Dispose(d);}
}
static class TlsWireReference{
    static int tests;
    static void Check(bool ok,string text){if(!ok)throw new Exception("FAIL "+text);Console.WriteLine("PASS "+text);tests++;}
    static async Task Run(string exe,string fixture,string role,string key,SslProtocols proto,bool wrong=false,bool wrongRoot=false){
        var pi=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        pi.ArgumentList.Add(role);pi.ArgumentList.Add(fixture);pi.ArgumentList.Add(key);
        pi.ArgumentList.Add(proto==SslProtocols.Tls12?"12":"13");
        pi.ArgumentList.Add(wrong&&!wrongRoot&&role=="client"?"wrong.example.test":"portable.example.test");
        pi.ArgumentList.Add(wrongRoot&&role=="client"?"other":"root");
        using var p=Process.Start(pi)??throw new Exception("start local test peer");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));var ct=timeout.Token;
        var stderrTask=p.StandardError.ReadToEndAsync(ct);
        var pipe=new PipeDuplex(p.StandardOutput.BaseStream,p.StandardInput.BaseStream);
        var ssl=new SslStream(pipe,leaveInnerStreamOpen:false);
        bool streamsClosed=false;
        void CloseStreams(){if(!streamsClosed){streamsClosed=true;ssl.Dispose();}}
        byte[] first=Enumerable.Range(0,6000).Select(i=>(byte)(i*29)).ToArray();
        byte[] second=Enumerable.Range(0,4000).Select(i=>(byte)(i*17+1)).ToArray();
        try{
            if(role=="server"){
                using var root=X509CertificateLoader.LoadCertificateFromFile(Path.Combine(fixture,wrongRoot?"other.der":"root.der"));
                var policy=new X509ChainPolicy{TrustMode=X509ChainTrustMode.CustomRootTrust,RevocationMode=X509RevocationMode.NoCheck,DisableCertificateDownloads=true,VerificationFlags=X509VerificationFlags.NoFlag};policy.CustomTrustStore.Add(root);
                bool authRejected=false;
                try{await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost=wrong&&!wrongRoot?"wrong.example.test":"portable.example.test",CertificateChainPolicy=policy,EnabledSslProtocols=proto},ct);}
                catch(AuthenticationException)when(wrong){authRejected=true;}
                if(wrong){
                    Check(authRejected,"stock client rejects portable server "+(wrongRoot?"wrong root ":"wrong hostname ")+proto);
                    CloseStreams();
                }else{
                    Check(ssl.IsAuthenticated&&ssl.SslProtocol==proto,"stock client authenticates portable server "+key+" "+proto);
                    await ssl.WriteAsync(first,ct);
                    byte[] recv=new byte[second.Length];await ssl.ReadExactlyAsync(recv,ct);
                    Check(second.AsSpan().SequenceEqual(recv),"stock client/portable server bidirectional wire payload "+key+" "+proto);
                    Check(await ssl.ReadAsync(new byte[1],ct)==0,"stock client receives native close_notify "+proto);
                    await ssl.ShutdownAsync();
                }
            }else{
                using var cert=X509Certificate2.CreateFromPemFile(Path.Combine(fixture,key+".pem"),Path.Combine(fixture,key+".key"));
                using var inter=X509CertificateLoader.LoadCertificateFromFile(Path.Combine(fixture,"inter.der"));
                var context=SslStreamCertificateContext.Create(cert,new X509Certificate2Collection(inter),offline:true);
                try{
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificateContext=context,EnabledSslProtocols=proto,ClientCertificateRequired=false},ct);
                    if(!wrong){
                        Check(ssl.IsAuthenticated&&ssl.SslProtocol==proto&&!ssl.IsMutuallyAuthenticated,"portable client authenticates stock server "+key+" "+proto);
                        byte[] recv=new byte[first.Length];await ssl.ReadExactlyAsync(recv,ct);
                        Check(first.AsSpan().SequenceEqual(recv),"stock server receives portable client wire payload "+key+" "+proto);
                        await ssl.WriteAsync(second,ct);await ssl.ShutdownAsync();
                        Check(await ssl.ReadAsync(new byte[1],ct)==0,"stock server receives native close_notify "+proto);
                    }
                }catch(AuthenticationException)when(wrong){}
                catch(IOException)when(wrong){}
                if(wrong)CloseStreams();
            }
            await p.WaitForExitAsync(ct);string stderr=await stderrTask;
            Console.WriteLine("WIRE "+role+" "+key+" "+proto+" exit="+p.ExitCode+"\n"+stderr.Trim());
            if(wrong)Check(p.ExitCode!=0&&stderr.Contains("REJECT handshake"),"cross-provider "+(wrongRoot?"wrong-root ":"wrong-host ")+"handshake rejected by wire peer "+role+" "+proto);
            else Check(p.ExitCode==0&&stderr.Contains("PASS native wire peer complete"),"native confirms exact wire bytes and mutual close_notify "+role+" "+key+" "+proto);
        }finally{
            CloseStreams();
            if(!p.HasExited){p.Kill();await p.WaitForExitAsync();}
        }
    }
    static async Task<int> Main(string[] args){
        if(args.Length!=2)return 2;
        foreach(string key in new[]{"leaf","ec"})foreach(var proto in new[]{SslProtocols.Tls12,SslProtocols.Tls13}){
            await Run(args[0],args[1],"server",key,proto);
            await Run(args[0],args[1],"client",key,proto);
        }
        foreach(var proto in new[]{SslProtocols.Tls12,SslProtocols.Tls13}){
            await Run(args[0],args[1],"server","leaf",proto,wrong:true);
            await Run(args[0],args[1],"client","leaf",proto,wrong:true);
            await Run(args[0],args[1],"server","leaf",proto,wrong:true,wrongRoot:true);
            await Run(args[0],args[1],"client","leaf",proto,wrong:true,wrongRoot:true);
        }
        Console.WriteLine($"Cross-provider authenticated wire: {tests} checks; no network");return 0;
    }
}
