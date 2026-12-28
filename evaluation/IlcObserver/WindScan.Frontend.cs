using System;
using WindAOT.ILC;

namespace ILCompiler;

// The host loads a private instance of the scanner assembly per invocation.
// Always enter the real ILC command and scanner, with no native code generation.
public sealed class WindScanFrontend : IScanFrontend
{
    public int Run(string[] arguments, IScanReceiver receiver, bool saveGraph) =>
        Program.RunManagedScan(arguments, receiver, saveGraph);
}

internal sealed partial class Program
{
    private static IScanReceiver LiveReceiver;
    private static bool SaveScanGraph;

    internal static int RunManagedScan(string[] arguments, IScanReceiver receiver, bool saveGraph)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (arguments is not ["--wind-scan-only", _, ..] || LiveReceiver != null)
            throw new InvalidOperationException("Expected a single scan-only invocation.");
        try
        {
            LiveReceiver = receiver;
            SaveScanGraph = saveGraph;
            return Main(arguments);
        }
        finally
        {
            LiveReceiver = null;
            SaveScanGraph = false;
        }
    }
}
