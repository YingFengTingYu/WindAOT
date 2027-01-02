using System;
using System.Runtime.InteropServices;
using System.Threading;

internal static class Program
{
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoGetApartmentType(out int type, out int qualifier);

    private static int finished;

    private static void Foreground(Thread entry)
    {
        if (Thread.CurrentThread.IsBackground) return;
        // Do not infer return from elapsed time. Main never changes its own
        // thread state, so wait for the runtime to retire the entry thread.
        while ((entry.ThreadState & (ThreadState.Background | ThreadState.Stopped)) == 0)
            Thread.Sleep(1);
        // Widen the gap between the state transition and the final write.
        Thread.Sleep(200);
        Console.WriteLine("PASS foreground after Main");
        Volatile.Write(ref finished, 1);
    }

#if WINDOW_STA
    [STAThread]
#endif
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 11;
        int result = args[0] switch
        {
            "entry 0" => 0,
            "entry 17" => 17,
            _ => -1
        };
        if (result < 0) return 12;
        Thread entry = Thread.CurrentThread;
        if (entry.IsBackground) return 13;
        ApartmentState apartment = entry.GetApartmentState();
        if (CoGetApartmentType(out int type, out int qualifier) < 0) return 14;
#if WINDOW_STA
        if (apartment != ApartmentState.STA || (type != 0 && type != 3)) return 15;
        Console.WriteLine(qualifier == 6 ? "PASS application STA" : "PASS STA");
#else
        if (apartment != ApartmentState.MTA || type != 1) return 16;
        Console.WriteLine("PASS MTA");
#endif
        var background = new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true };
        if (!background.IsBackground) return 19;
        background.Start();
        // Force a timed sleep on the entry apartment even when the worker
        // entered its infinite wait before Start returned. VC12 can otherwise
        // skip this path depending on thread scheduling.
        Thread.Sleep(1);
        while ((background.ThreadState & ThreadState.WaitSleepJoin) == 0) Thread.Sleep(1);
        Console.WriteLine("PASS background waiting");

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (Volatile.Read(ref finished) != 1 || Environment.ExitCode != result)
            {
                Console.WriteLine("FAIL ProcessExit order or code");
                Environment.ExitCode = 18;
                return;
            }
            Console.WriteLine("PASS ProcessExit");
        };

        new Thread(() => Foreground(entry)).Start();
        Console.WriteLine(result == 0 ? "PASS returning 0" : "PASS returning 17");
        return result;
    }
}
