using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Dn2Cpp;
using WindAOT.ILC;

namespace WindAOT;

internal static partial class IlcScanner
{
    // Both compilers ship a DependencyAnalysisFramework with the same simple
    // name. Share only the contract and BCL, keeping all scanner state isolated.
    private sealed class ScannerContext(string directory) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == typeof(IScanFrontend).Assembly.GetName().Name)
                return typeof(IScanFrontend).Assembly;
            if (name.Name is "System.CommandLine" or "ILCompiler.TypeSystem" or "ILCompiler.Compiler"
                or "ILCompiler.DependencyAnalysisFramework" or "ILCompiler.MetadataTransform"
                or "ILCompiler.RyuJit" or "ILCompiler.Diagnostics")
                return LoadFromAssemblyPath(Path.Combine(directory, name.Name + ".dll"));
            return null;
        }
    }

    private static IlcScanGraph ScanInProcess(Inputs inputs, string scanner, string[] arguments,
        string? capture, string? feedbackHash)
    {
        var images = inputs.Libraries.Prepend(inputs.Main).Select(i =>
            new IlcScanGraph.LiveInput(i.Name, i.Mvid, i.Sha256, checked((int)new FileInfo(i.File).Length)));
        var receiver = new IlcScanGraph.Receiver(images, RuntimePack(out _).Keys
            .Select(key => Path.GetFileNameWithoutExtension(key)));
        var context = new ScannerContext(Path.GetDirectoryName(scanner)!);
        var time = Stopwatch.StartNew();
        try
        {
            var assembly = context.LoadFromAssemblyPath(scanner);
            var entry = assembly.GetType("ILCompiler.WindScanFrontend", throwOnError: true)!;
            if (Activator.CreateInstance(entry) is not IScanFrontend frontend)
                throw new InvalidDataException("The scanner does not implement the host contract.");
            int result = frontend.Run(arguments, receiver, capture != null);
            if (result != 0) throw new InvalidDataException($"In-process ILC scan failed (exit {result}).");
            var graph = receiver.Complete(capture, feedbackHash);
            Console.WriteLine($"ILC: in-process scan completed in {time.Elapsed.TotalSeconds:F2}s "
                + (capture == null ? "(direct marked nodes)." : "(direct marked nodes and diagnostic capture)."));
            return graph;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException
            or OperationCanceledException or InvalidDataException))
        {
            throw new InvalidDataException($"In-process ILC scan failed: {error.GetBaseException().Message}", error);
        }
        finally
        {
            context.Unload();
        }
    }
}
