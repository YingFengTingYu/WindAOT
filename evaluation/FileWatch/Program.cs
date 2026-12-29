using System.Diagnostics;

string root = Directory.CreateTempSubdirectory("wind-watch-").FullName;
try
{
    string created = Path.Combine(root, "created.txt");
    string written = Path.Combine(root, "existing.txt");
    string renamed = Path.Combine(root, "renamed.txt");
    string stopped = Path.Combine(root, "stopped.txt");
    string resumed = Path.Combine(root, "resumed.txt");
    string filtered = Path.Combine(root, "ignored.tmp");
    string cancel = Path.Combine(root, "cancel.txt");

    // A separate pre-existing file avoids matching a delayed Changed from creation.
    File.WriteAllText(written, "before");
    using var signal = new AutoResetEvent(false);
    using var source = new CancellationTokenSource();
    using var watcher = new FileSystemWatcher(root, "*.txt")
    {
        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
    };
    var events = new List<FileSystemEventArgs>();
    Exception? error = null;
    void Record(object sender, FileSystemEventArgs e)
    {
        lock (events)
        {
            events.Add(e);
            if (e.FullPath == stopped || e.FullPath == filtered)
                error = new IOException("Unexpected event: " + e.Name);
            if (e.ChangeType == WatcherChangeTypes.Created && e.FullPath == cancel)
                source.Cancel();
            signal.Set();
        }
    }
    void Expect(WatcherChangeTypes kind, string path, string? oldPath = null, CancellationToken token = default)
    {
        var clock = Stopwatch.StartNew();
        WaitHandle[] handles = [token.WaitHandle, signal];
        while (true)
        {
            lock (events)
            {
                if (error != null) throw new IOException("File watcher failed.", error);
                foreach (var e in events)
                {
                    if (e.ChangeType == kind && e.FullPath == path &&
                        (oldPath == null || (e is RenamedEventArgs r && r.OldFullPath == oldPath)))
                        return;
                }
            }
            int remaining = 5000 - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) throw new TimeoutException("Missing notification: " + Path.GetFileName(path));
            if (WaitHandle.WaitAny(handles, remaining) == 0)
                token.ThrowIfCancellationRequested();
        }
    }

    watcher.Created += Record;
    watcher.Changed += Record;
    watcher.Renamed += Record;
    watcher.Deleted += Record;
    watcher.Error += (_, e) =>
    {
        lock (events)
        {
            error = e.GetException();
            signal.Set();
        }
    };

    if (!watcher.WaitForChanged(WatcherChangeTypes.Created, 50).TimedOut || watcher.EnableRaisingEvents)
        throw new InvalidOperationException("Timeout must restore the disabled state.");
    Console.WriteLine("timeout");
    watcher.EnableRaisingEvents = true;
    File.WriteAllText(filtered, "skip");
    File.WriteAllText(created, "new");
    Expect(WatcherChangeTypes.Created, created);
    Console.WriteLine("created");
    File.AppendAllText(written, "after");
    Expect(WatcherChangeTypes.Changed, written);
    Console.WriteLine("changed");
    File.Move(created, renamed);
    Expect(WatcherChangeTypes.Renamed, renamed, created);
    Console.WriteLine("renamed");
    File.Delete(renamed);
    Expect(WatcherChangeTypes.Deleted, renamed);
    Console.WriteLine("deleted");
    watcher.EnableRaisingEvents = false;
    File.WriteAllText(stopped, "skip");
    watcher.EnableRaisingEvents = true;
    // A later event fences prior activity without relying on sleeps or event counts.
    File.WriteAllText(resumed, "again");
    Expect(WatcherChangeTypes.Created, resumed);
    Console.WriteLine("filtered stopped resumed");

    // Cancel the caller's wait from a real watcher callback.
    File.WriteAllText(cancel, "cancel");
    try
    {
        Expect(WatcherChangeTypes.Deleted, resumed, token: source.Token);
        throw new InvalidOperationException("Expected cancellation.");
    }
    catch (OperationCanceledException e) when (e.CancellationToken == source.Token)
    {
        Console.WriteLine("canceled");
    }
    File.Delete(resumed);
    Expect(WatcherChangeTypes.Deleted, resumed);
    watcher.EnableRaisingEvents = false;
    Console.WriteLine("still active");
}
finally
{
    Directory.Delete(root, recursive: true);
}
