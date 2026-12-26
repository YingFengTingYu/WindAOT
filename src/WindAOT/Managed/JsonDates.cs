namespace WindAOT.Managed;

internal sealed partial class JsonOutput
{
    private void Pair(int number)
    {
        Put((char)('0' + number / 10));
        Put((char)('0' + number % 10));
    }

    // DateTimeOffset writes its local clock and an explicit offset, including
    // +00:00 for UTC. Fractional seconds have 100 ns precision and no trailing
    // zeroes. Write the plus sign directly, as the framework date writer does.
    internal void Timestamp(DateTimeOffset value)
    {
        Put('"');
        int year = value.Year;
        Pair(year / 100); Pair(year % 100);
        Put('-'); Pair(value.Month);
        Put('-'); Pair(value.Day);
        Put('T'); Pair(value.Hour);
        Put(':'); Pair(value.Minute);
        Put(':'); Pair(value.Second);
        int fraction = (int)(value.Ticks % TimeSpan.TicksPerSecond);
        if (fraction != 0)
        {
            Put('.');
            for (int place = 1_000_000; fraction != 0; place /= 10)
            {
                Put((char)('0' + fraction / place));
                fraction %= place;
            }
        }
        int minutes = (int)(value.Offset.Ticks / TimeSpan.TicksPerMinute);
        Put(minutes < 0 ? '-' : '+');
        minutes = Math.Abs(minutes);
        Pair(minutes / 60);
        Put(':'); Pair(minutes % 60);
        Put('"');
    }
}
