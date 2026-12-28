using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.IO.Pipes;
using System.Net.Sockets;
using Microsoft.Win32.SafeHandles;

// Run the current application recursively, with no shell or external commands.
const string key = "WINDAOT_UNIX_PROCESS_PROBE";
const string value = "值=mañana=Ω🐣";
const string quoted = "one two \"三\" \\";
const string stdin = "管道🔆";
const string directory = "进程 子目录";

static void Check(bool result, string label)
{
    if (!result) throw new InvalidOperationException(label);
}

if (args is ["pressure", var direction, var descriptor])
{
    using var pipe = new AnonymousPipeClientStream(direction == "read" ? PipeDirection.In : PipeDirection.Out,
        new SafePipeHandle(int.Parse(descriptor), true));
    try
    {
        if (direction == "read") _ = pipe.Read(new byte[1]);
        else pipe.Write(new byte[1]);
        throw new InvalidOperationException("nonblocking transfer unexpectedly succeeded");
    }
    catch (IOException e) when (e.InnerException is SocketException error)
    {
        Console.WriteLine($"{direction}|{error.NativeErrorCode}|{error.SocketErrorCode}|connected={pipe.IsConnected}");
    }
    return 0;
}

if (args is ["pair", var inputFd, var outputFd])
{
    // check.py gives this child both ends of either a FIFO or a socketpair
    // and closes all parent copies before it releases the start barrier.
    Check(Console.ReadLine() == "start", "start barrier");
    using var input = new AnonymousPipeClientStream(PipeDirection.In, new SafePipeHandle(int.Parse(inputFd), true));
    using var output = new AnonymousPipeClientStream(PipeDirection.Out, new SafePipeHandle(int.Parse(outputFd), true));
    byte[] bytes = Encoding.UTF8.GetBytes(value);
    output.Write(bytes);
    byte[] received = new byte[bytes.Length];
    input.ReadExactly(received);
    Check(Encoding.UTF8.GetString(received) == value, "descriptor payload");
    input.Dispose();
    try
    {
        output.Write(bytes);
        throw new InvalidOperationException("write to closed peer succeeded");
    }
    catch (IOException e) when (e.InnerException is SocketException error)
    {
        Console.WriteLine($"pair|{error.NativeErrorCode}|{error.SocketErrorCode}|connected={output.IsConnected}");
    }
    return 0;
}

if (args.Length != 0)
{
    Check(args is ["child", quoted, "", value], "child argument list");
    Check(Environment.GetEnvironmentVariable(key) == value, "child environment override");
    Check(Path.GetFileName(Environment.CurrentDirectory) == directory, "child working directory");
    Check(Console.ReadLine() == stdin && Console.ReadLine() == null, "input and EOF");
    Console.WriteLine("ok " + stdin);
    Console.Error.WriteLine("err " + value);
    return 37;
}

string executable = Environment.ProcessPath ?? throw new InvalidOperationException("missing executable");
string childDirectory = Directory.CreateDirectory(directory).FullName;
var settings = new ProcessStartInfo(executable)
{
    UseShellExecute = false,
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    StandardInputEncoding = new UTF8Encoding(false),
    StandardOutputEncoding = Encoding.UTF8,
    StandardErrorEncoding = Encoding.UTF8,
    WorkingDirectory = childDirectory
};
if (Path.GetFileName(executable) == "dotnet")
    settings.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
settings.ArgumentList.Add("child");
settings.ArgumentList.Add(quoted);
settings.ArgumentList.Add("");
settings.ArgumentList.Add(value);
string? prior = Environment.GetEnvironmentVariable(key);
settings.Environment[key] = value;
using (Process process = Process.Start(settings) ?? throw new InvalidOperationException("start"))
{
    Check(!process.WaitForExit(0), "pipe should block child");
    process.StandardInput.WriteLine(stdin);
    process.StandardInput.Close();
    Check(process.WaitForExit(15000), "child timeout");
    string output = process.StandardOutput.ReadToEnd();
    string error = process.StandardError.ReadToEnd();
    Check(process.HasExited && process.ExitCode == 37 && process.WaitForExit(0), "exit status");
    Check(output == "ok " + stdin + Environment.NewLine, "stdout");
    Check(error == "err " + value + Environment.NewLine, "stderr");
    Check(Environment.GetEnvironmentVariable(key) == prior, "environment isolation");
    Console.WriteLine("child|37|argv|environment|cwd|stdin|stdout|stderr|ok");
}
try
{
    using Process? missing = Process.Start(new ProcessStartInfo(Path.Combine(childDirectory, "absent"))
    {
        UseShellExecute = false
    });
    throw new InvalidOperationException("missing path");
}
catch (Win32Exception error) when (error.NativeErrorCode == 2)
{
    Console.WriteLine("missing|ENOENT|ok");
}
return 0;
