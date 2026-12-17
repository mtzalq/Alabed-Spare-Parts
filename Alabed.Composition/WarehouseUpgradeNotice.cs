using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Domain.Entities.Settings;

namespace Alabed.Composition;

/// <summary>One nonblocking upgrade notice per database, with no warehouse inferred.</summary>
public sealed class WarehouseUpgradeNotice(IServiceScopeFactory scopes)
{
    private const string Key = "WarehouseMainUpgradeNoticeShown";
    public async Task<bool> TakeAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var settings = s.ServiceProvider.GetRequiredService<ISettingsRepository>();
        if (await settings.GetAsync(Key, ct) is not null) return false;
        var rows = await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListWarehousesAsync(ct);
        if (rows.Count < 2 || rows.Any(w => w.IsMain)) return false;
        await settings.SetAsync(new AppSetting(Key, "true"), ct);
        await s.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
        return true;
    }
}
