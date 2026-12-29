using System.Runtime.InteropServices;

namespace Dn2Cpp.Runtime;

internal static class Marshalling
{
    // Run CoreLib's constructor so its exact type, HResult and message survive.
    internal static void ThrowDirective(string message) => throw new MarshalDirectiveException(message);
}
