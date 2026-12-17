using Alabed.Application.Abstractions;
using Alabed.Application.Services;

namespace Alabed.Composition;

/// <summary>Startup-loaded business zone for synchronous screen defaults. Event instants remain UTC.</summary>
public sealed class ScreenBusinessClock(ISystemClock clock)
{
    private TimeZoneInfo zone = BusinessDateService.ResolveZone(BusinessDateService.DefaultZoneId);
    public void Configure(TimeZoneInfo value) => zone = value;
    public DateTime Now() => DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc), zone), DateTimeKind.Unspecified);
}
