using Alabed.Application.Abstractions;
using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>PO-67: the one source of "what business day is it". Instants stay UTC; a business day is the date of that instant in the
/// configured business time zone (default Africa/Cairo). The device zone is never consulted. This does not protect against a wrong
/// system clock: it only stops a wrong or travelling device zone from moving the books.</summary>
public sealed class BusinessDateService
{
    public const string DefaultZoneId = "Africa/Cairo";
    private readonly ISystemClock clock;
    private readonly ISettingsRepository? settingsRepo;

    /// <param name="settingsRepo">Null means "no stored setting": the default zone applies.</param>
    public BusinessDateService(ISystemClock clock, ISettingsRepository? settingsRepo = null)
    {
        this.clock = clock;
        this.settingsRepo = settingsRepo;
    }

    public static TimeZoneInfo ResolveZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            throw new DomainException("المنطقة الزمنية مش معروفة. اختار منطقة زمنية صحيحة للنشاط من الإعدادات.");
        }
    }

    public async Task<TimeZoneInfo> ZoneAsync(CancellationToken ct = default)
    {
        var setting = settingsRepo is null ? null : await settingsRepo.GetAsync(Alabed.Domain.Entities.Settings.AppSetting.BusinessTimeZoneKey, ct);
        return ResolveZone(string.IsNullOrWhiteSpace(setting?.Value) ? DefaultZoneId : setting.Value.Trim());
    }

    /// <summary>The business date of a UTC instant. Unspecified is supported only for UTC storage values (EF SQLite loses Kind); Local is rejected.</summary>
    public static DateOnly DateOf(DateTime utc, TimeZoneInfo zone)
    {
        if (utc.Kind == DateTimeKind.Local) throw new ArgumentException("مطلوب وقت عالمي محفوظ، مش وقت محلي للجهاز.", nameof(utc));
        var u = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(u, zone));
    }

    public async Task<DateOnly> TodayAsync(CancellationToken ct = default) => DateOf(clock.UtcNow, await ZoneAsync(ct));

    public async Task<DateOnly> DateOfAsync(DateTime utc, CancellationToken ct = default) => DateOf(utc, await ZoneAsync(ct));
}
