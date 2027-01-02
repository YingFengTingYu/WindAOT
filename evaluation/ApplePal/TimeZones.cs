internal static partial class Program
{
    private static void TimeZones()
    {
        // Fixed historical transitions, independent of the host time zone.
        var pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var nepal = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        var winter = new DateTime(2024, 1, 15, 12, 34, 56, DateTimeKind.Utc).AddTicks(7);
        var summer = winter.AddMonths(6);
        Check(pacific.GetUtcOffset(winter) == TimeSpan.FromHours(-8) &&
            pacific.GetUtcOffset(summer) == TimeSpan.FromHours(-7) &&
            nepal.GetUtcOffset(winter) == TimeSpan.FromMinutes(345), "IANA offsets");
        var converted = TimeZoneInfo.ConvertTimeFromUtc(winter, nepal);
        Check(converted.Kind == DateTimeKind.Unspecified && converted.Ticks - winter.Ticks == TimeSpan.FromMinutes(345).Ticks &&
            TimeZoneInfo.ConvertTimeToUtc(converted, nepal) == winter, "fractional time zone round trip");
        var skipped = new DateTime(2024, 3, 10, 2, 30, 0);
        var repeated = new DateTime(2024, 11, 3, 1, 30, 0);
        Check(pacific.IsInvalidTime(skipped) && pacific.IsAmbiguousTime(repeated), "DST gap and fold");
        try
        {
            _ = TimeZoneInfo.ConvertTimeToUtc(skipped, pacific);
            throw new InvalidOperationException("invalid time accepted");
        }
        catch (ArgumentException) { }
        var offsets = pacific.GetAmbiguousTimeOffsets(repeated);
        Check(offsets.Length == 2 && offsets.Contains(TimeSpan.FromHours(-8)) &&
            offsets.Contains(TimeSpan.FromHours(-7)) &&
            TimeZoneInfo.ConvertTimeToUtc(repeated, pacific) == new DateTime(2024, 11, 3, 9, 30, 0, DateTimeKind.Utc),
            "ambiguous offsets");
        Check(!TimeZoneInfo.TryFindSystemTimeZoneById("Invalid/WindAOT", out var missing) && missing == null,
            "missing time zone");
        Console.WriteLine("PASS IANA zones DST gap fold and subsecond round trip");
    }
}
