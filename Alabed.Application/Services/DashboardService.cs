using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;

namespace Alabed.Application.Services;

public sealed record DashboardDebtorRow(Guid PartyId, string PartyName, Money Outstanding, int OldestDaysPast);

/// <summary>DSH-01/04: the home tiles. Every number is computed from its source report/journal so a tile always matches the screen it opens (DSH-02).</summary>
public sealed record DashboardTiles(
    DateOnly Date,
    Money TodaySales,
    Money TodayReceipts,
    Money CashInDrawer,
    Money IncomingChequesDueThisWeek,
    Money IncomingChequesOverdue,
    Money OutgoingChequesDueThisWeek,
    Money OutgoingChequesOverdue,
    int LowStockCount,
    IReadOnlyList<DashboardDebtorRow> TopDebtors,
    IReadOnlyList<AccountingRevenueRow>? SalesHistory = null, int ApproximateBusinessDateRows = 0);

public class DashboardService(
    ICatalogRepository catalog,
    ISalesInvoiceRepository salesInvoices,
    IPartyPaymentRepository payments,
    IChequeRepository cheques,
    TreasuryJournalService treasury,
    ReportsService reports,
    ISystemClock clock,
    BusinessDateService? businessDate = null)
{
    private readonly BusinessDateService business = businessDate ?? new BusinessDateService(clock);
    public async Task<DashboardTiles> GetAsync(int topDebtors = 10, CancellationToken ct = default)
    {
        var today = await business.TodayAsync(ct);   // PO-67: business day, not the UTC date

        var todayReport=await reports.GetIncomeStatementAsync(today,today,ct);
        var todaySales=todayReport.Revenue;

        var todayReceipts = (await payments.ListPostedAsync(ct: ct))
            .Where(p => p.Date == today && p.Direction == PaymentDirection.Receipt)
            .Aggregate(Money.Zero, (sum, p) => sum + p.Amount);

        var cashInDrawer = Money.Zero;
        foreach (var method in (await catalog.ListPaymentMethodsAsync(ct)).Where(m => m.IsCash && m.IsActive))
            cashInDrawer += await treasury.GetBalanceAsync(method.Id, ct);

        var pendingCheques = await cheques.ListAsync(status: ChequeStatus.Pending, ct: ct);
        var weekEnd = today.AddDays(7);
        Money Sum(Func<Domain.Entities.Payments.Cheque, bool> predicate) =>
            pendingCheques.Where(predicate).Aggregate(Money.Zero, (sum, c) => sum + c.Amount);
        var incomingDue = Sum(c => c.Direction == ChequeDirection.Incoming && c.DueDate >= today && c.DueDate <= weekEnd);
        var incomingOverdue = Sum(c => c.Direction == ChequeDirection.Incoming && c.DueDate < today);
        var outgoingDue = Sum(c => c.Direction == ChequeDirection.Outgoing && c.DueDate >= today && c.DueDate <= weekEnd);
        var outgoingOverdue = Sum(c => c.Direction == ChequeDirection.Outgoing && c.DueDate < today);

        var lowStockCount = (await reports.GetLowStockAsync(ct)).Count;

        var aging = await reports.GetDebtAgingAsync(today, ct);
        var debtors = aging.Rows
            .Where(r => r.IsCustomer)
            .GroupBy(r => (r.PartyId, r.PartyName))
            .Select(g => new DashboardDebtorRow(
                g.Key.PartyId, g.Key.PartyName,
                g.Aggregate(Money.Zero, (sum, r) => sum + r.Outstanding),
                g.Max(r => r.DaysPast)))
            // Stage 6 (D3): a party in credit is not a debtor. The aging can now show a negative total for
            // someone who paid more than they owe, and that party must not appear on the debtors tile.
            .Where(r => r.Outstanding > Money.Zero)
            .OrderByDescending(r => r.Outstanding)
            .Take(topDebtors)
            .ToList();

        return new DashboardTiles(
            today, todaySales, todayReceipts, cashInDrawer,
            incomingDue, incomingOverdue, outgoingDue, outgoingOverdue,
            lowStockCount, debtors, todayReport.RevenueHistory, todayReport.ApproximateBusinessDateRows);
    }
}
