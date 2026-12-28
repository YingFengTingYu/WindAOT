using System.Reflection;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;

public class PublicApi
{
    public class Nested { }
    public enum VisibleEnum { First }
    internal class PrivatePart { }
}

public class Envelope<T> { }

internal class Hidden
{
    public class Invisible { }
    public enum HiddenEnum { First }
    public class NestedGeneric<T> { }
}

class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Touch() => GC.KeepAlive(new object[] {
        new PublicApi(), new PublicApi.Nested(), PublicApi.VisibleEnum.First, new PublicApi.PrivatePart(),
        new Hidden(), new Hidden.Invisible(), Hidden.HiddenEnum.First, new Hidden.NestedGeneric<string>(),
        new Envelope<int>(), new Envelope<string>()
    });

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The probe inspects the retained assembly surface.")]
    static void Main()
    {
        Touch();
        var assembly = typeof(Program).Assembly;
        Console.WriteLine(assembly.GetName().Name);
        try
        {
            var refs = assembly.GetReferencedAssemblies();
            if (refs.GetType() != typeof(AssemblyName[]) || refs.Length == 0) throw new Exception("reference array");
            var again = assembly.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; ++i)
            {
                if (ReferenceEquals(refs[i], again[i]) || refs[i].FullName != again[i].FullName)
                    throw new Exception("aliased or reordered reference");
                Console.WriteLine(refs[i].FullName);
            }
        }
        catch (PlatformNotSupportedException) { Console.WriteLine("refs unsupported"); }
        Type[] exported = assembly.GetExportedTypes();
        if (exported.GetType() != typeof(Type[]) || exported.Length != 4)
            throw new Exception("export count " + exported.Length);
        int found = 0;
        foreach (var type in exported)
        {
            if (type == typeof(PublicApi)) found |= 1;
            if (type == typeof(PublicApi.Nested)) found |= 2;
            if (type == typeof(PublicApi.VisibleEnum)) found |= 4;
            if (type == typeof(Envelope<>)) found |= 8;
        }
        if (found != 15 || typeof(Hidden.Invisible).IsVisible || typeof(Hidden.HiddenEnum).IsVisible
            || typeof(Hidden.NestedGeneric<>).IsVisible) throw new Exception("visibility");
        Console.WriteLine("Export visibility passed");
    }
}
