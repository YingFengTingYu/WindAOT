static class Program
{
    static TimeSpan Minutes(int value) => new(value * TimeSpan.TicksPerMinute);

    // Returning a value and initializing an address-taken local exercise both IL forms.
    static DateTimeOffset Create(int year, int month, int day, int hour, int minute, int second,
        int millisecond, int microsecond, TimeSpan offset) =>
        new(year, month, day, hour, minute, second, millisecond, microsecond, offset);

    static void Probe(int year, int month, int day, int hour, int minute, int second,
        int millisecond, int microsecond, TimeSpan offset)
    {
        try
        {
            var value = Create(year, month, day, hour, minute, second, millisecond, microsecond, offset);
            Console.WriteLine(value.Ticks);
            Console.WriteLine(value.UtcTicks);
            Console.WriteLine(value.Offset.Ticks);
            Console.WriteLine(value.Millisecond);
            Console.WriteLine(value.Microsecond);
            Console.WriteLine(value.Nanosecond);
            Console.WriteLine(value.EqualsExact(new DateTimeOffset(value.Ticks, offset)));
            Console.WriteLine(DateTimeOffset.Equals(value, new DateTimeOffset(value.UtcTicks, TimeSpan.Zero)));
        }
        catch (ArgumentException e)
        {
            Console.WriteLine(e.GetType().Name);
            Console.WriteLine(e.ParamName ?? "(none)");
        }
    }

    static void Main()
    {
        TimeSpan east = Minutes(345);
        var local = new DateTimeOffset(2000, 2, 29, 0, 1, 2, 3, 4, east);
        Console.WriteLine(local.UtcDateTime.Ticks);
        Console.WriteLine(local.DateTime.Ticks);
        Console.WriteLine(local.Ticks - new DateTimeOffset(2000, 2, 29, 0, 1, 2, east).Ticks);
        Console.WriteLine(local.Ticks - new DateTimeOffset(2000, 2, 29, 0, 1, 2, 3, east).Ticks);
        Console.WriteLine(local.EqualsExact(new DateTimeOffset(local.DateTime, east)));
        Console.WriteLine(local.Equals(new DateTimeOffset(local.UtcDateTime)));

        Probe(1, 1, 1, 0, 0, 0, 0, 0, TimeSpan.Zero);
        Probe(1, 1, 1, 14, 0, 0, 0, 1, Minutes(840));
        Probe(9999, 12, 31, 9, 59, 59, 999, 999, Minutes(-840));
        Probe(9999, 12, 31, 23, 59, 59, 999, 999, TimeSpan.Zero);
        Probe(2024, 2, 29, 23, 59, 59, 999, 999, Minutes(-210));
        Probe(2000, 2, 29, 0, 0, 0, 501, 7, east);
        Probe(1969, 12, 31, 23, 59, 59, 0, 999, Minutes(-1));

        foreach (int invalid in new[] { -1, 1000, int.MinValue, int.MaxValue })
            Probe(2024, 2, 29, 1, 2, 3, 999, invalid, east);
        Probe(2024, 2, 29, 1, 2, 3, 1000, -1, east);
        Probe(1900, 2, 29, 1, 2, 3, 0, -1, east);
        Probe(2024, 2, 29, 1, 2, 60, 0, 0, east);
        Probe(2024, 2, 29, 1, 2, 3, 0, 0, new TimeSpan(1));
        Probe(2024, 2, 29, 1, 2, 3, 0, 0, Minutes(-841));
        Probe(0, 13, 32, 24, 60, 60, 1000, 1000, Minutes(841));
        Probe(1, 1, 1, 0, 0, 0, 1000, 1000, Minutes(1));
        Probe(9999, 12, 31, 23, 59, 59, 999, 999, Minutes(-1));
    }
}
