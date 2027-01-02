using System.Diagnostics;
using System.Runtime.Versioning;

internal static partial class Program
{
    // Creating a file can also generate Changed. Append to a separate
    // existing file so a delayed notification cannot satisfy that check.
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("maccatalyst")]
    private static void Watch()
    {
        string folder = Directory.CreateTempSubdirectory("wind-apple-watch-").FullName;
        try
        {
            string existing = Path.Combine(folder, "existing.probe");
            File.WriteAllText(existing, "before");
            using var signal = new AutoResetEvent(false);
            // FSEvents may replay the setup write after we start the
            // stream. Scope the timeout to a name not yet created.
            using var watcher = new FileSystemWatcher(folder, "数据.probe");
            var events = new List<FileSystemEventArgs>();
            Exception? error = null;
            void Record(object sender, FileSystemEventArgs change)
            {
                lock (events)
                {
                    events.Add(change);
                    signal.Set();
                }
            }
            void Expect(Action operation, WatcherChangeTypes kind, string name, string? oldName = null)
            {
                int first;
                lock (events) first = events.Count;
                operation();
                var clock = Stopwatch.StartNew();
                while (true)
                {
                    lock (events)
                    {
                        if (error != null) throw new IOException("FileSystemWatcher", error);
                        while (first < events.Count)
                        {
                            var change = events[first++];
                            if (change.ChangeType == kind && change.Name == name &&
                                (oldName == null || change is RenamedEventArgs rename && rename.OldName == oldName))
                                return;
                        }
                    }
                    int remaining = 7000 - (int)clock.ElapsedMilliseconds;
                    if (remaining <= 0 || !signal.WaitOne(remaining))
                        throw new TimeoutException($"Missing {kind} event for {name}");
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
            Check(watcher.WaitForChanged(WatcherChangeTypes.Created, 80).TimedOut &&
                !watcher.EnableRaisingEvents, "watch timeout");
            watcher.Filter = "*.probe";
            watcher.EnableRaisingEvents = true;
            string source = Path.Combine(folder, "数据.probe");
            string target = Path.Combine(folder, "renamed.probe");
            Expect(() => File.WriteAllText(source, "one"), WatcherChangeTypes.Created, "数据.probe");
            Expect(() => File.AppendAllText(existing, "after"), WatcherChangeTypes.Changed, "existing.probe");
            Expect(() => File.Move(source, target), WatcherChangeTypes.Renamed, "renamed.probe", "数据.probe");
            Expect(() => File.Delete(target), WatcherChangeTypes.Deleted, "renamed.probe");
        }
        finally { Directory.Delete(folder, true); }
        Console.WriteLine(OperatingSystem.IsMacCatalyst() ?
            "PASS Mac Catalyst FileSystemWatcher" : "PASS macOS FileSystemWatcher");
    }
}
