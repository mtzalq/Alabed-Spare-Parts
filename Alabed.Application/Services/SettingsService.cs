using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Settings;

namespace Alabed.Application.Services;

/// <summary>
/// Typed access over AppSetting with the decided defaults (PO-07, P-02, PO-03).
/// Setters persist immediately (a staged-but-unsaved setting used to leak until an unrelated
/// SaveChanges; the WPF lane had to work around it). The read-only ctor is for services that
/// only read settings; calling a setter on it throws instead of silently staging.
/// </summary>
public class SettingsService
{
    private readonly ISettingsRepository settings;
    private readonly IUnitOfWork? uow;

    public SettingsService(ISettingsRepository settings) => this.settings = settings;

    public SettingsService(ISettingsRepository settings, IUnitOfWork uow)
    {
        this.settings = settings;
        this.uow = uow;
    }

    public async Task<bool> TrackInventoryAsync(CancellationToken ct = default) =>
        // Owner rule 2026-11-30: stock tracking is always on (no selling what is not in stock).
        await Task.FromResult(true);

    public async Task<bool> AllowNegativeStockAsync(CancellationToken ct = default) =>
        // Owner rule 2026-11-30: negative stock is not allowed anywhere; any stored value is ignored.
        await Task.FromResult(false);

    public async Task<CostingMethod> CostingMethodAsync(CancellationToken ct = default)
    {
        var setting = await settings.GetAsync(AppSetting.CostingMethodKey, ct);
        return setting is not null && Enum.TryParse<CostingMethod>(setting.Value, out var m)
            ? m
            : CostingMethod.WeightedAverage;
    }

    public async Task<string> CurrencyNameAsync(CancellationToken ct = default)
    {
        var setting = await settings.GetAsync(AppSetting.CurrencyNameKey, ct);
        return string.IsNullOrWhiteSpace(setting?.Value) ? "جنيه مصري" : setting.Value;
    }

    /// <summary>Kept so callers compile: tracking is always on, the value is ignored.</summary>
    public Task SetTrackInventoryAsync(bool value, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Selling into negative stock was removed; turning it ON is refused, OFF is a no-op.</summary>
    public Task SetAllowNegativeStockAsync(bool value, CancellationToken ct = default) =>
        value ? throw new DomainException("البيع بالسالب اتلغى.") : Task.CompletedTask;

    public async Task SetCostingMethodAsync(CostingMethod method, CancellationToken ct = default) =>
        await SetAndSaveAsync(new AppSetting(AppSetting.CostingMethodKey, method.ToString()), ct);

    /// <summary>PO-67: the business time zone id (IANA, e.g. Africa/Cairo). Stored as an explicit setting; the machine zone is never used.</summary>
    public async Task<string> BusinessTimeZoneIdAsync(CancellationToken ct = default)
    {
        var setting = await settings.GetAsync(AppSetting.BusinessTimeZoneKey, ct);
        return string.IsNullOrWhiteSpace(setting?.Value) ? BusinessDateService.DefaultZoneId : setting.Value.Trim();
    }

    public async Task SetBusinessTimeZoneAsync(string zoneId, CancellationToken ct = default)
    {
        var id = (zoneId ?? "").Trim();
        BusinessDateService.ResolveZone(id);   // refuses an unknown id before anything is stored
        await SetAndSaveAsync(new AppSetting(AppSetting.BusinessTimeZoneKey, id), ct);
    }

    private async Task SetAndSaveAsync(AppSetting setting, CancellationToken ct)
    {
        if (uow is null)
            throw new InvalidOperationException(
                "This SettingsService was constructed read-only (no IUnitOfWork); use the (ISettingsRepository, IUnitOfWork) ctor for writes.");
        await settings.SetAsync(setting, ct);
        await uow.SaveChangesAsync(ct);
    }

    private async Task<bool> GetBoolAsync(string key, bool @default, CancellationToken ct)
    {
        var setting = await settings.GetAsync(key, ct);
        return setting is not null && bool.TryParse(setting.Value, out var b) ? b : @default;
    }
}
