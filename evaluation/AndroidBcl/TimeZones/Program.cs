static class Program
{
    private const string NewYork = "America/New_York";
    private const string Shanghai = "Asia/Shanghai";
    private const string Eastern = "Eastern Standard Time";
    private static int _passed;

    private static void Check(bool ok, string name)
    {
        if (!ok)
            throw new InvalidOperationException(name);
        ++_passed;
    }

    private static DateTime Utc(int year, int month, int day, int hour = 12, int minute = 0)
        => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static void Missing(string id)
    {
        Check(!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var result) && result is null,
            "TryFind accepted " + id);
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            ++_passed;
            return;
        }
        throw new InvalidOperationException("Find accepted " + id);
    }

    private static void CheckLocal(DateTime utc, TimeZoneInfo zone)
    {
        DateTime wall = utc.ToLocalTime();
        Check(wall.Kind == DateTimeKind.Local && wall.Ticks - utc.Ticks == zone.GetUtcOffset(utc).Ticks
            && wall == TimeZoneInfo.ConvertTimeFromUtc(utc, zone), "local offset");
        Check(wall.ToUniversalTime() == utc && new DateTimeOffset(wall).UtcDateTime == utc,
            "local round trip");
    }

    private static void Offset(TimeZoneInfo zone, DateTime utc, int hours, bool dst)
    {
        TimeSpan expected = TimeSpan.FromHours(hours);
        Check(zone.GetUtcOffset(utc) == expected && zone.IsDaylightSavingTime(utc) == dst,
            zone.Id + " offset/DST at UTC ticks " + utc.Ticks);
        DateTimeOffset value = TimeZoneInfo.ConvertTime(new DateTimeOffset(utc), zone);
        Check(value.Offset == expected && value.UtcDateTime == utc, zone.Id + " conversion");
    }

    private static void CheckNewYork(TimeZoneInfo zone)
    {
        Offset(zone, Utc(2006, 3, 20), -5, false);
        Offset(zone, Utc(2007, 3, 20), -4, true);
        Offset(zone, Utc(2024, 3, 10, 6, 59), -5, false);
        Offset(zone, Utc(2024, 3, 10, 7), -4, true);
        var gap = new DateTime(2024, 3, 10, 2, 30, 0);
        Check(zone.IsInvalidTime(gap) && !zone.IsAmbiguousTime(gap), "NY spring gap");
        bool rejected = false;
        try { TimeZoneInfo.ConvertTimeToUtc(gap, zone); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "NY spring gap conversion");

        var overlap = new DateTime(2023, 11, 5, 1, 30, 0);
        Check(zone.IsAmbiguousTime(overlap) && !zone.IsInvalidTime(overlap), "NY fall overlap");
        var offsets = zone.GetAmbiguousTimeOffsets(overlap);
        Check(offsets.Length == 2 && offsets[0] == TimeSpan.FromHours(-5)
            && offsets[1] == TimeSpan.FromHours(-4), "NY overlap offsets");
        Check(TimeZoneInfo.ConvertTimeFromUtc(Utc(2023, 11, 5, 5, 30), zone) == overlap
            && TimeZoneInfo.ConvertTimeFromUtc(Utc(2023, 11, 5, 6, 30), zone) == overlap
            && TimeZoneInfo.ConvertTimeToUtc(overlap, zone) == Utc(2023, 11, 5, 6, 30),
            "NY overlap conversions");
    }

    private static void CheckSystemZones(bool invariant)
    {
        bool mapped = TimeZoneInfo.TryConvertIanaIdToWindowsId(NewYork, out string? windows);
        Check(invariant ? !mapped && windows is null : mapped && windows == Eastern,
            "IANA to Windows");
        mapped = TimeZoneInfo.TryConvertWindowsIdToIanaId(Eastern, out string? iana);
        Check(invariant ? !mapped && iana is null : mapped && iana == NewYork,
            "Windows to IANA");

        // Windows needs ICU to map IANA names to registry entries. Android reads IANA IDs directly.
        bool windowsIds = invariant && OperatingSystem.IsWindows();
        if (windowsIds)
        {
            Missing(NewYork);
            Missing(Shanghai);
        }
        TimeZoneInfo ny = TimeZoneInfo.FindSystemTimeZoneById(windowsIds ? Eastern : NewYork);
        TimeZoneInfo cn = TimeZoneInfo.FindSystemTimeZoneById(windowsIds ? "China Standard Time" : Shanghai);
        Check(ny.HasIanaId == !windowsIds && cn.HasIanaId == !windowsIds, "zone ID type");
        CheckNewYork(ny);
        Offset(cn, Utc(1991, 1, 15), 8, false);
        // The Windows China Standard Time registry entry lacks the 1991 PRC summer rule.
        bool summer = !OperatingSystem.IsWindows();
        Offset(cn, Utc(1991, 7, 15), summer ? 9 : 8, summer);
        Offset(cn, Utc(1992, 7, 15), 8, false);
        Offset(cn, Utc(2024, 7, 15), 8, false);
    }

    private static int Main(string[] args)
    {
        string mode = args.Length == 0 ? "full" : args[0];
        if (args.Length > 2 || mode is not ("full" or "invariant" or "utc-only"))
        {
            Console.Error.WriteLine("TimeZones [full|invariant|utc-only] [expected-local-id]");
            return 2;
        }
        try
        {
            var local = TimeZoneInfo.Local;
            Console.WriteLine("TimeZones " + mode + " local=" + local.Id);
            Check(local.Id.Length != 0 && (args.Length < 2 || args[1] == local.Id), "local ID");
            CheckLocal(Utc(2024, 1, 15), local);
            CheckLocal(Utc(2024, 7, 15), local);
            Check(TimeZoneInfo.FindSystemTimeZoneById("utc") == TimeZoneInfo.Utc, "UTC lookup");
            Offset(TimeZoneInfo.Utc, Utc(2024, 7, 15), 0, false);
            Missing("");
            Missing("UTC\0x");
            Missing("Unknown/NoSuchZone");
            if (mode == "utc-only")
            {
                var zones = TimeZoneInfo.GetSystemTimeZones();
                Check(local.Id == "UTC" && zones.Count == 1 && zones[0].Id == "UTC", "UTC only");
                Missing(NewYork);
                Missing(Shanghai);
                Missing("Etc/UTC");
            }
            else
            {
                CheckSystemZones(mode == "invariant");
            }
            Console.WriteLine("TimeZones PASS " + _passed);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("TimeZones FAIL after " + _passed + " checks. " + e);
            return 1;
        }
    }
}
