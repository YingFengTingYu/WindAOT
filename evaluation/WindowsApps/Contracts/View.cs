using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;

namespace Contracts;

internal static class ViaDirective { public static int Read() => 11; }
internal static class ViaDescriptor { public static int Read() => 13; }
internal static class ViaDependency { public static int Read() => 17; }
internal static class ViaParameter { public static int Read() => 19; }

public sealed partial class View : IFrameworkViewSource, IFrameworkView
{
    private CoreWindow? window;

    // Neither the lookup nor its caller statically references the first two
    // types. Only the project descriptors can keep their method bodies.
    [UnconditionalSuppressMessage("Trimming", "IL2057")]
    [UnconditionalSuppressMessage("Trimming", "IL2075")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Lookup(string suffix)
    {
        var type = Type.GetType(string.Concat("Contracts.Via", suffix), throwOnError: true);
        return (int)type!.GetMethod("Read")!.Invoke(null, null)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Read([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type)
        => (int)type.GetMethod("Read")!.Invoke(null, null)!;

    [DynamicDependency("Read", typeof(ViaDependency))]
    public static void Main()
    {
        if (!AppContext.TryGetSwitch("Contracts.UseProjection", out bool useProjection) || !useProjection ||
            (string?)AppContext.GetData("Contracts.Label") != "private-option" ||
            !AppContext.TryGetSwitch("System.Threading.ThreadPool.UseWindowsThreadPool", out bool osPool) || osPool)
            throw new InvalidOperationException("Lost SDK runtime options.");
        Console.WriteLine("PASS AppContext runtime configuration");
        if (Lookup("Directive") != 11 || Lookup("Descriptor") != 13 ||
            Lookup("Dependency") != 17 || Read(typeof(ViaParameter)) != 19)
            throw new InvalidOperationException("Reflection contract lost.");
        Console.WriteLine("PASS RdXmlFile TrimmerRootDescriptor DynamicDependency DynamicallyAccessedMembers");
        CoreApplication.Run(new View());
    }

    public IFrameworkView CreateView() => this;
    public void Initialize(CoreApplicationView applicationView) => applicationView.Activated += Activated;
    private void Activated(CoreApplicationView sender, IActivatedEventArgs args)
    {
        sender.Activated -= Activated;
        if (args is not ILaunchActivatedEventArgs launch || launch.Kind != ActivationKind.Launch)
            throw new InvalidOperationException("Missing launch activation.");
        window!.Activate();
        Console.WriteLine("PASS projected view");
        _ = window.Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => Console.WriteLine("PASS dispatch"));
    }
    public void SetWindow(CoreWindow value) => window = value;
    public void Load(string entryPoint) { }
    public void Run() => window!.Dispatcher.ProcessEvents(CoreProcessEventsOption.ProcessUntilQuit);
    public void Uninitialize() { }
}
