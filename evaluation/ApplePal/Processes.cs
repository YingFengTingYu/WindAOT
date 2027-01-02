using System.Diagnostics;

internal static partial class Program
{
    private static void Processes()
    {
        using var self = Process.GetCurrentProcess();
        Check(self.Id == Environment.ProcessId, "current process identity");
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
        {
            var start = self.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            TimeSpan finish;
            do
            {
                Thread.SpinWait(10000);
                self.Refresh();
                finish = self.TotalProcessorTime;
            } while (finish <= start && wall.ElapsedMilliseconds < 2000);

            Check(start >= TimeSpan.Zero && finish > start, "process CPU time did not advance");
            var user = self.UserProcessorTime;
            var kernel = self.PrivilegedProcessorTime;
            var end = self.TotalProcessorTime;
            var slack = TimeSpan.FromMilliseconds(32);
            Check(user >= TimeSpan.Zero && kernel >= TimeSpan.Zero && end >= finish &&
                user + kernel >= finish - slack && user + kernel <= end + slack, "process CPU components");
            Console.WriteLine("PASS process CPU time");
        }
        else
        {
            Unsupported(() => _ = self.TotalProcessorTime, "total CPU time");
            Unsupported(() => _ = self.UserProcessorTime, "user CPU time");
            Unsupported(() => _ = self.PrivilegedProcessorTime, "kernel CPU time");
            Unsupported(() => _ = self.StartTime, "process start time");
            Console.WriteLine("PASS process CPU time unavailable");
        }
    }
}
