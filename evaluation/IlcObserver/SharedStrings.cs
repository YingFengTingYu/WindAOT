// The regular runtime build uses an Arcade generator for this resource accessor.
// The diagnostic build embeds the same ILLink.Shared .resx through the stock SDK.
namespace ILLink.Shared;

internal static class SharedStrings
{
    internal static System.Resources.ResourceManager ResourceManager { get; } =
        new("ILCompiler.Compiler.SharedStrings", typeof(SharedStrings).Assembly);

    internal static string InterfaceRequiresMismatchMessage => ResourceManager.GetString(nameof(InterfaceRequiresMismatchMessage));
    internal static string ImplementationRequiresMismatchMessage => ResourceManager.GetString(nameof(ImplementationRequiresMismatchMessage));
    internal static string BaseRequiresMismatchMessage => ResourceManager.GetString(nameof(BaseRequiresMismatchMessage));
    internal static string DerivedRequiresMismatchMessage => ResourceManager.GetString(nameof(DerivedRequiresMismatchMessage));
}
