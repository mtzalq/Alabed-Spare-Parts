using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Parties;
using Alabed.Presentation.Core.Parties;

namespace Alabed.Composition;

/// <summary>Customers and suppliers over CatalogService / ICatalogRepository. One DI scope per call. Codes are made here (C-0001, S-0001).</summary>
public sealed class ScopedPartiesGateway(IServiceScopeFactory scopes) : IPartiesGateway
{
    private static PartyRow Row(Party p) => new(p.Id, p.Code, p.Name, p.Type, p.Phone, p.Address, p.IsActive);

    public async Task<IReadOnlyList<PartyRow>> SearchAsync(string? query, PartyType? only, bool includeStopped, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var cash = await sp.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct);
        var q = (query ?? "").Trim();
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (await sp.GetRequiredService<ICatalogRepository>().ListPartiesAsync(ct))
            .Where(p => p.Id != cash && (includeStopped || p.IsActive))
            .Where(p => only is null || p.Type == only || p.Type == PartyType.Both)
            .Where(p => words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || (p.Phone ?? "").Contains(w) || p.Code.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => p.Code).ThenBy(p => p.Name).Take(200).Select(Row).ToList();
    }

    /// <summary>Backend v35 type-ahead: contains on name/code, prefix first, active only, small take.</summary>
    public async Task<IReadOnlyList<PartyRow>> SuggestAsync(string? text, bool suppliers, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var list = await s.ServiceProvider.GetRequiredService<CatalogService>().SearchPartiesAsync(text, suppliers, 10, ct);
        return list.Select(p => new PartyRow(p.Id, p.Code, p.Name, suppliers ? PartyType.Supplier : PartyType.Customer, p.Phone, null, true)).ToList();
    }

    public async Task<PartyRow> AddAsync(string name, PartyType type, string? phone, string? address, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider; var repo = sp.GetRequiredService<ICatalogRepository>();
        var prefix = type == PartyType.Supplier ? "S" : "C";
        var n = (await repo.ListPartiesAsync(ct)).Count(p => p.Code.StartsWith(prefix + "-")) + 1;
        string code; do { code = $"{prefix}-{n++:0000}"; } while (await repo.PartyCodeExistsAsync(code, ct));
        var id = await sp.GetRequiredService<CatalogService>().CreatePartyAsync(code, name, type, phone, address, ct: ct);
        return Row((await repo.GetPartyAsync(id, ct))!);
    }

    public async Task UpdateAsync(Guid id, string name, PartyType type, string? phone, string? address, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var p = await sp.GetRequiredService<ICatalogRepository>().GetPartyAsync(id, ct) ?? throw new DomainException("الطرف ده مش موجود.");
        p.UpdateDetails(name, type, phone, address, p.CreditLimit, p.DefaultPriceListId);
        await sp.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
    }

    public async Task SetActiveAsync(Guid id, bool active, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var p = await sp.GetRequiredService<ICatalogRepository>().GetPartyAsync(id, ct) ?? throw new DomainException("الطرف ده مش موجود.");
        if (active) p.Activate(); else p.Deactivate();
        await sp.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
    }

    public async Task AddOpeningBalanceAsync(Guid id, long piastres, BalanceSide side, DateOnly date, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        await s.ServiceProvider.GetRequiredService<CatalogService>().AddPartyOpeningBalanceAsync(id, piastres / 100m, side, date, ct);
    }
}
