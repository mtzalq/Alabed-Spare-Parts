using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Settings;

namespace Alabed.Composition;

/// <summary>
/// PO-65: the main warehouse is the one explicitly marked. There is no "first in the list" fallback: with several warehouses and none marked,
/// anything that needs "the" warehouse is refused with a plain instruction, before anything is saved or posted.
/// </summary>
internal static class MainWarehouse
{
    public const string MissingDocumentMessage = "اختر المخزن من خانة المخزن في المستند وبعدين جرّب تاني. تعيين الرئيسي مش بيغيّر مخزن المستند المحفوظ.";
    public const string NoMainMessage = "اختر المخزن من خانة المخزن في المستند. ولو عايز مخزن افتراضي للمستندات الجديدة، افتح \"تحويل بين المخازن\"، اختار المخزن في خانة \"من مخزن\" واضغط \"تعيين المخزن المختار كرئيسي\".";

    public static Task<Guid?> GetAsync(IServiceProvider sp, CancellationToken ct)
        => sp.GetRequiredService<CatalogService>().GetMainWarehouseIdAsync(ct);

    public static async Task<Guid> RequireAsync(IServiceProvider sp, Guid? selected, CancellationToken ct)
        => selected ?? await GetAsync(sp, ct) ?? throw new Alabed.Domain.Common.DomainException(NoMainMessage);

    /// <summary>Makes sure at least one warehouse exists, without needing a main (used by screens that let the user choose one).</summary>
    public static async Task EnsureAnyAsync(IServiceProvider sp, CancellationToken ct)
    {
        var list = await sp.GetRequiredService<ICatalogRepository>().ListWarehousesAsync(ct);
        if (list.Count == 0) await sp.GetRequiredService<CatalogService>().CreateWarehouseAsync("الرئيسي", ct);
    }
}

/// <summary>Stock tracking is always on and negative stock is forbidden (backend v36). The old switch stays as a no-op so callers compile.</summary>
public sealed class ScopedInventorySettings(IServiceScopeFactory scopes) : IInventorySettings
{
    public async Task<bool> IsTrackingAsync(CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SettingsService>().TrackInventoryAsync(ct); }

    public async Task SetTrackingAsync(bool on, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        await MainWarehouse.EnsureAnyAsync(s.ServiceProvider, ct);   // make sure a warehouse exists
    }
}
