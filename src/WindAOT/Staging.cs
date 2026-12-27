namespace WindAOT;

internal static class Staging
{
    internal static void Publish(string source, string destination, bool archive = false) =>
        Retry(() =>
        {
            // The destination may appear after the initial CLI check. Both
            // operations must still fail in that case, even on a later retry.
            if (archive) File.Move(source, destination);
            else Directory.Move(source, destination);
        }, destination);

    internal static void Clean(string scratch) =>
        Retry(() =>
        {
            if (Directory.Exists(scratch) && (File.GetAttributes(scratch) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(scratch, true);
        });

    private static void Retry(Action operation, string? destination = null)
    {
        // A Windows reader without FILE_SHARE_DELETE can temporarily block
        // renaming the whole directory, reported as ERROR_ACCESS_DENIED.
        for (int delay = 20; ; delay *= 2)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && delay <= 320
                && error is IOException or UnauthorizedAccessException
                && (error.HResult & 0xffff) is 5 or 32 or 33
                && (destination == null || !Path.Exists(destination)))
            {
                Thread.Sleep(delay);
            }
        }
    }
}
