using System.Threading;

namespace Dn2Cpp.Runtime;

// Let CoreLib supply the exception's message, HResult, index and mutex.
internal static class UnixWaitResults
{
    internal static void ThrowAbandoned(int index, WaitHandle? handle)
    {
        if (handle is null) throw new AbandonedMutexException();
        throw new AbandonedMutexException(index, handle);
    }
}
