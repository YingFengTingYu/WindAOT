using System.Runtime.InteropServices;

public struct Tracked
{
    public object Child;
}

public static class Probe
{
    public static void UnsafeBytes() => Console.WriteLine(MemoryMarshal.AsBytes(new Tracked[1].AsSpan()).Length);
    public static void Good() => Console.WriteLine("dead code was trimmed");
    public static void Bad() => Console.WriteLine(System.IO.File.ReadAllText("never-run"));
    public static int BadSignature(object input) => 3;
}
