using System.Diagnostics;
using System.Runtime.Versioning;

internal static partial class Program
{
    // FSEvents may report a write made immediately before the stream was
    // scheduled. Start from an empty directory and create each file only
    // after the corresponding watcher has been enabled.
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("maccatalyst")]
    private static void Watch()
    {
        string folder = Directory.CreateTempSubdirectory("wind-apple-watch-").FullName;
        try
        {
            using var signal = new AutoResetEvent(false);
            using var watcher = new FileSystemWatcher(folder, "*.probe");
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
            void Expect(WatcherChangeTypes kind, string name)
            {
                var clock = Stopwatch.StartNew();
                while (true)
                {
                    lock (events)
                    {
                        if (error != null) throw new IOException("FileSystemWatcher", error);
                        if (events.Exists(e => e.ChangeType == kind && e.Name == name)) return;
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
            watcher.EnableRaisingEvents = true;
            string source = Path.Combine(folder, "数据.probe");
            string target = Path.Combine(folder, "renamed.probe");
            File.WriteAllText(source, "one");
            Expect(WatcherChangeTypes.Created, "数据.probe");
            File.AppendAllText(source, "two");
            Expect(WatcherChangeTypes.Changed, "数据.probe");
            File.Move(source, target);
            Expect(WatcherChangeTypes.Renamed, "renamed.probe");
            File.Delete(target);
            Expect(WatcherChangeTypes.Deleted, "renamed.probe");
        }
        finally { Directory.Delete(folder, true); }
        Console.WriteLine(OperatingSystem.IsMacCatalyst() ?
            "PASS Mac Catalyst FileSystemWatcher" : "PASS macOS FileSystemWatcher");
    }
}
