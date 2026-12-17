using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Dashboard;

namespace Alabed.Composition;

/// <summary>
/// TEMPORARY source for the profit card: the existing income statement (RPT-09) plus the stock ledger,
/// until the backend's own profit service ships. The card only knows <see cref="IProfitCardGateway"/>,
/// so replacing this class with the real one is a one-line change in AppHost.
/// </summary>
public sealed class ScopedProfitCardGateway(IServiceScopeFactory scopes) : IProfitCardGateway
{
    public async Task<ProfitCardData> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from) (from, to) = (to, from);
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var reports = sp.GetRequiredService<ReportsService>();

        // Six equal-length periods ending at `to`: the current one, the previous one the delta compares
        // against, and four older ones for the strip. One statement per period, nothing else is read.
        var days = to.DayNumber - from.DayNumber + 1;
        var periods = new List<(DateOnly From, DateOnly To, IncomeStatement Statement)>(6);
        for (var i = 5; i >= 0; i--)
        {
            var periodTo = to.AddDays(-i * days);
            var periodFrom = periodTo.AddDays(-(days - 1));
            periods.Add((periodFrom, periodTo, await reports.GetIncomeStatementAsync(periodFrom, periodTo, ct)));
        }

        var current = periods[^1].Statement;
        var previous = periods[^2].Statement;
        var unknownCost = await UnknownCostItemsAsync(sp, from, to, ct);

        return new ProfitCardData(
            from, to,
            Figures(current), Figures(previous),
            unknownCost,
            current.ApproximateBusinessDateRows,
            periods.Select(p => new ProfitHistoryPoint(p.From, p.To, Figures(p.Statement).Net)).ToList());
    }

    private static ProfitFigures Figures(IncomeStatement s) =>
        new(s.Revenue, s.SalesReturns, s.CostOfGoodsSold, s.Expenses);

    /// <summary>
    /// Distinct items sold in the period whose stock issue carried no cost at all: their cost is zero in the
    /// ledger, so without the flag they would read as pure profit (DEF-95 on the sales-and-profit report).
    /// </summary>
    private static async Task<int> UnknownCostItemsAsync(IServiceProvider sp, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var stock = sp.GetRequiredService<IStockRepository>();
        var zone = await sp.GetRequiredService<BusinessDateService>().ZoneAsync(ct);
        var items = new HashSet<Guid>();
        foreach (var m in await stock.ListAllMovementsAsync(ct))
        {
            if (m.MovementType != StockMovementType.SaleIssue) continue;
            if (m.UnitCost is not null || m.CostAmount is not null) continue;
            var day = m.BusinessDate ?? BusinessDateService.DateOf(m.Date, zone);
            if (day < from || day > to) continue;
            items.Add(m.ProductId);
        }
        return items.Count;
    }
}
