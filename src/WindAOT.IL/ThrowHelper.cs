using System.Diagnostics.CodeAnalysis;

namespace Internal.TypeSystem;

// ILReader is shared with ILC. Its only type-system dependency here is
// the failure path for a truncated instruction stream.
internal static class ThrowHelper
{
    [DoesNotReturn]
    internal static void ThrowInvalidProgramException() =>
        throw new BadImageFormatException("Truncated IL operand.");
}
