namespace Alabed.Application.Services;

/// <summary>
/// Documents carry a time of day with their date (schema v12). Storage is the PICKED WALL-CLOCK
/// time, kept as-is (tester decision after the UTC round-trip proved lossy across DST changes):
/// no timezone conversion anywhere, so what the user picks is exactly what is stored and shown.
/// The method names are kept for the shipped WPF API; both are pass-throughs now.
/// </summary>
public static class DocumentTime
{
    /// <summary>Keep an entered wall-clock time unchanged. Missing time defaults to the configured business zone.</summary>
    public static TimeOnly ToUtc(DateOnly date, TimeOnly? localTime, DateTime utcNow, TimeZoneInfo? businessZone = null)
        => localTime ?? TimeOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), businessZone ?? BusinessDateService.ResolveZone(BusinessDateService.DefaultZoneId)));

    /// <summary>The stored wall-clock time to display, unchanged.</summary>
    public static TimeOnly? ToLocal(DateOnly date, TimeOnly? storedTime) => storedTime;
}
