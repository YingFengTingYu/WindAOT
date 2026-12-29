using System.Globalization;

static class Program
{
    static readonly DateTime Sample = new(2024, 2, 29, 17, 6, 7);
    static readonly object Box = Sample;

    static string Observe(string name)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var culture = CultureInfo.GetCultureInfo(name);
            CultureInfo.CurrentCulture = culture;
            var f = culture.DateTimeFormat;
            string text = Box.ToString()!;
            string day = string.Format(culture, "{0:d}", Box);
            if (!f.IsReadOnly || !ReferenceEquals(f.Calendar, culture.Calendar) ||
                text != Sample.ToString("G", f) || day != Sample.ToShortDateString() ||
                !DateTime.TryParse(text, culture, DateTimeStyles.None, out var value) || value != Sample)
                throw new InvalidOperationException(name);

            var copy = (CultureInfo)culture.Clone();
            copy.DateTimeFormat.ShortDatePattern = "yyyy'~'MM'~'dd";
            if (Sample.ToString("d", copy) != "2024~02~29" || Sample.ToString("d", culture) != day)
                throw new InvalidOperationException("culture cache");
            return string.Join("|", name, text, day, Sample.ToLongDateString(), f.GetMonthName(2),
                f.GetDayName(DayOfWeek.Thursday), f.FirstDayOfWeek.ToString(), f.CalendarWeekRule.ToString());
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    static void Main()
    {
        // Enter the PAL from multiple threads and print in a stable order.
        string[] names = ["zh-CN", "en-US", "de-DE", "fr-FR", "en-GB", "ja-JP", ""];
        var results = new string[names.Length];
        using var start = new ManualResetEventSlim();
        var threads = new Thread[names.Length];
        for (int i = 0; i < names.Length; ++i)
        {
            int index = i;
            threads[i] = new Thread(() =>
            {
                start.Wait();
                results[index] = Observe(names[index]);
            });
            threads[i].Start();
        }
        start.Set();
        foreach (var thread in threads) thread.Join();
        for (int i = 0; i < names.Length; ++i)
        {
            if (results[i] != Observe(names[i])) throw new InvalidOperationException("culture changed");
            Console.WriteLine(results[i]);
        }
    }
}
