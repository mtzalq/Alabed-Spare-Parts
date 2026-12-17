using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Dashboard;

namespace Alabed.Composition;

public sealed class ScopedDashboardGateway(IServiceScopeFactory scopes) : IDashboardGateway
{
    public async Task<DashboardData> GetAsync(int topDebtors, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var t = await s.ServiceProvider.GetRequiredService<DashboardService>().GetAsync(topDebtors, ct);
        return new DashboardData(t.TodaySales, t.TodayReceipts, t.CashInDrawer, t.IncomingChequesDueThisWeek, t.IncomingChequesOverdue,
            t.OutgoingChequesDueThisWeek, t.OutgoingChequesOverdue, t.LowStockCount,
            t.TopDebtors.Select(d => new DebtorRow(d.PartyName, d.Outstanding, d.OldestDaysPast)).ToList(), (t.SalesHistory ?? []).Select(AccountingHistoryDisplay.Row).ToList(), t.ApproximateBusinessDateRows);
    }
}
