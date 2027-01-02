using System.Globalization;

internal static partial class Program
{
    private static void Eras()
    {
        var calendar = new JapaneseCalendar();
        var heisei = new DateTime(2019, 4, 30);
        var reiwa = heisei.AddDays(1);
        int previous = calendar.GetEra(heisei);
        int next = calendar.GetEra(reiwa);
        Check(next == previous + 1 && calendar.GetYear(heisei) == 31 && calendar.GetYear(reiwa) == 1,
            "Japanese era boundary");
        Check(calendar.ToDateTime(6, 1, 1, 0, 0, 0, 0, next) == new DateTime(2024, 1, 1), "explicit era");

        // Use the platform's newest era instead of baking an era ID into the test.
        int latest = calendar.Eras[0];
        var expected = calendar.ToDateTime(6, 1, 1, 0, 0, 0, 0, latest);
        Check(calendar.ToDateTime(6, 1, 1, 0, 0, 0, 0, Calendar.CurrentEra) == expected, "current Japanese era");
        var format = (DateTimeFormatInfo)CultureInfo.GetCultureInfo("ja-JP").DateTimeFormat.Clone();
        format.Calendar = calendar;
        Check(format.GetEraName(next) == "令和" && format.GetEraName(previous) == "平成",
            "Japanese era symbols");
        Check(format.GetEraName(Calendar.CurrentEra) == format.GetEraName(latest), "current era symbol");
        Console.WriteLine("PASS Japanese calendar current era and transition");
    }
}
