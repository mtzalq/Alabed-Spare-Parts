using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>RPT-03/LED-01 + PO-05: the statement plus the pending-cheques line.</summary>
public sealed record PartyStatementReport(PartyStatement Statement, Money PendingIncomingCheques);

public sealed record DailyTreasuryRow(
    Guid MethodId, string MethodName, Money ReceiptsIn, Money PaymentsOut, Money ExpensesOut,
    Money IncomeIn, Money TransferIn, Money TransferOut, Money Net);

/// <summary>RPT-01/06: profit per item from the cost recorded on the sale movement (T-RPT-06a).</summary>
public sealed record SalesProfitItemRow(
    Guid ProductId, string ProductName, Quantity QuantitySold,
    Money Revenue, Money Cost, Money Profit, double? MarginFraction,
    /// <summary>No costed movement for (part of) this item: Profit is 0 and the screen shows "التكلفة غير معروفة".</summary>
    bool CostUnknown);

public sealed record SalesProfitReport(
    /// <summary>Revenue of known-cost rows only, so TotalRevenue - TotalCost == GrossProfit always (DEF-95).</summary>
    Money TotalRevenue, Money TotalCost, Money GrossProfit,
    /// <summary>Revenue of rows with unknown cost - real money, excluded from the profit arithmetic above.</summary>
    Money UnknownCostRevenue,
    IReadOnlyList<SalesProfitItemRow> ByItem,
    /// <summary>
    /// PO-60/63: "فروق تقييم مرتجعات شراء" - signed sum of ValuationVariance (supplier credit minus stock value
    /// removed) of posted, non-voided purchase returns dated in the period. Positive = in the owner's favour.
    /// Shown as its own line; never folded into GrossProfit. Zero when no returns carry a variance.
    /// </summary>
    Money PurchaseReturnValuationVariance = default, IReadOnlyList<AccountingRevenueRow>? RevenueHistory = null, int UnknownEventAttributionRows = 0, IReadOnlyList<AccountingRevenueRow>? PurchaseReturnVarianceHistory = null);

/// <summary>RPT-12: one open installment in the due/overdue report (T-PAY-04a).</summary>
public sealed record DueInstallmentRow(
    Guid InstallmentId, Guid SalesInvoiceId, string? InvoiceNumber, Guid? CustomerId, string CustomerName,
    int InstallmentNo, DateOnly DueDate, Money Amount, Money Outstanding, int DaysOverdue);

/// <summary>BAT-03/RPT-11: a batch with stock whose expiry falls inside the alert window or has passed.</summary>
public sealed record ExpiringBatchRow(
    Guid BatchId, Guid ProductId, string ProductName, string BatchNo,
    DateOnly? ExpiryDate, Quantity OnHand, int DaysLeft, bool IsExpired);

/// <summary>RPT-09: income statement over a period.</summary>
public sealed record AccountingRevenueRow(DateOnly Date, DocumentKind Kind, Guid DocumentId, string? Number, Money Amount, bool IsCancellation, bool IsVoided, bool ApproximateDate);

public sealed record IncomeStatement(
    Money Revenue, Money SalesReturns, Money NetRevenue, Money CostOfGoodsSold,
    Money GrossProfit, Money Expenses, Money OtherIncome, Money NetProfit,
    int ApproximateBusinessDateRows = 0, IReadOnlyList<AccountingRevenueRow>? RevenueHistory = null,
    /// <summary>Value of counted shortages in the period (stocktaking losses), subtracted from NetProfit.
    /// It was never in the statement, so a shortage reduced the stock value and left the profit overstated.</summary>
    Money StockLoss = default);

/// <summary>
/// Home-screen profit card, one period. NetProfit = Sales - Returns - CostOfGoodsSold - Expenses - UnknownCostSales.
/// The last term sets aside the sales whose cost was never recorded, so an uncosted item never reads as 100%
/// profit and the subtraction printed on the card always lands on the printed figure. When every sold item
/// carries a cost, UnknownCostSales is zero and the formula is exactly the four lines.
/// </summary>
public sealed record ProfitPeriod(
    DateOnly From, DateOnly To,
    Money Sales, Money Returns, Money CostOfGoodsSold, Money Expenses, Money NetProfit,
    /// <summary>Distinct items sold in the period whose cost was never recorded - the "غير محسوب" alert count.</summary>
    int UnknownCostCount,
    /// <summary>Invoice/return lines behind UnknownCostCount (the same item can be sold more than once).</summary>
    int UnknownCostLineCount,
    /// <summary>Revenue set aside because its cost is unknown: part of Sales, never part of NetProfit.
    /// Signed - a period holding only returns of unknown-cost goods shows a negative figure.</summary>
    Money UnknownCostSales,
    /// <summary>Distinct items sold at a recorded cost of zero. Recorded data, so they stay in the arithmetic, but the card flags them.</summary>
    int ZeroCostCount,
    int ZeroCostLineCount);

/// <summary>Home-screen profit card: the period, the equal-length period immediately before it, and the change between them.</summary>
public sealed record ProfitSummary(
    ProfitPeriod Current,
    ProfitPeriod Previous,
    /// <summary>Percent change of the net profit against Previous; null when the previous net profit is zero (nothing to compare).</summary>
    double? NetProfitChangePercent,
    /// <summary>Percent change of the sales figure against Previous; null when the previous sales are zero.</summary>
    double? SalesChangePercent,
    /// <summary>Income vouchers recorded in the current period. NOT part of NetProfit (the card's formula stops at
    /// expenses); returned so the screen can say so instead of silently disagreeing with the income statement.</summary>
    Money OtherIncome,
    /// <summary>Revenue and cost rows whose business date had to be inferred from the stored instant (legacy rows).</summary>
    int ApproximateBusinessDateRows = 0);

/// <summary>RPT-09: simplified balance sheet at a date. Equity is the balancing figure (retained result).</summary>
public sealed record BalanceSheet(
    Money CashAndBanks, Money Inventory, Money CustomerReceivables, Money ChequesUnderCollection,
    Money TotalAssets, Money SupplierPayables, Money TotalLiabilities, Money Equity);

/// <summary>RPT-05: one stock movement of a product with its source document and running on-hand.</summary>
public sealed record ItemMovementRow(
    DateTime Date, StockMovementType MovementType, DocumentKind SourceDocType, Guid SourceDocId,
    Guid WarehouseId, string WarehouseName, Quantity BaseQuantity, Money? UnitCost, bool CostUnknown,
    Quantity RunningOnHand, DateOnly? BusinessDate = null, bool ApproximateBusinessDate = false, bool? IsCancellation = null);

/// <summary>RPT-02: purchases by period - grand total, per item, per supplier.</summary>
public sealed record PurchasesReport(
    Money GrandTotal,
    IReadOnlyList<PurchasesByItemRow> ByItem,
    IReadOnlyList<PurchasesBySupplierRow> BySupplier);
public sealed record PurchasesByItemRow(Guid ProductId, string ProductName, Quantity Quantity, Money Amount);
public sealed record PurchasesBySupplierRow(Guid SupplierId, string SupplierName, int InvoiceCount, Money Amount);

/// <summary>LED-03: one open invoice in the aging report. Age basis (DEF-16): due date when set, else invoice date; the basis used is shown per row.</summary>
public sealed record DebtAgingRow(
    Guid PartyId, string PartyName, bool IsCustomer,
    DocumentKind InvoiceKind, Guid InvoiceId, string? Number,
    DateOnly InvoiceDate, DateOnly? DueDate, bool AgeFromDueDate,
    int DaysPast, string Bucket, Money Outstanding);

public sealed record DebtAgingBuckets(Money Days0To30, Money Days31To60, Money Days61To90, Money Over90);

/// <summary>LED-03: aging of open receivables (customers) and payables (suppliers), per invoice.</summary>
public sealed record DebtAgingReport(
    IReadOnlyList<DebtAgingRow> Rows, DebtAgingBuckets CustomerTotals, DebtAgingBuckets SupplierTotals);

public sealed record StockValuationRow(
    Guid ProductId, string Code, string ProductName, Guid WarehouseId, string WarehouseName,
    Quantity OnHand, Money? AverageCost, Money StockValue, bool CostUnknown);

public sealed record LowStockRow(
    Guid ProductId, string Code, string ProductName, Quantity OnHand, Quantity MinStock);

public sealed record TopItemsReport(IReadOnlyList<TopItemRow> Rows, IReadOnlyList<AccountingRevenueRow> RevenueHistory, int UnknownEventAttributionRows);

public sealed record TopItemRow(Guid ProductId, string ProductName, Quantity QuantitySold, Money Revenue);

/// <summary>
/// Reports backend (RPT). Everything is computed live from posted documents and the stock
/// ledger (GEN-03); voided documents never contribute. All queries are one list read per
/// source, grouped in memory - no per-row round-trips.
/// </summary>
public class ReportsService(
    ICatalogRepository catalog,
    ISalesInvoiceRepository salesInvoices,
    IPurchaseInvoiceRepository purchaseInvoices,
    IPartyPaymentRepository payments,
    IExpenseRepository expenses,
    IChequeRepository cheques,
    IStockRepository stock,
    PartyLedgerService ledger,
    IIncomeVoucherRepository? incomes = null, ITreasuryTransferRepository? transfers = null,
    IInstallmentRepository? installmentRepo = null, ISalesReturnRepository? salesReturns = null,
    IPurchaseReturnRepository? purchaseReturns = null,
    BusinessDateService? businessDate = null)
{
    private readonly BusinessDateService business = businessDate ?? new BusinessDateService(new UtcClockForDefaults());
    /// <summary>Statement with running balances plus the pending "شيكات تحت التحصيل" amount (PO-05).</summary>
    public async Task<PartyStatementReport> GetPartyStatementAsync(
        Guid partyId, DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        var statement = await ledger.GetStatementAsync(partyId, from, to, ct);
        var pending = (await cheques.ListAsync(
                ChequeDirection.Incoming, ChequeStatus.Pending, partyId, ct: ct))
            .Aggregate(Money.Zero, (sum, c) => sum + c.Amount);
        return new PartyStatementReport(statement, pending);
    }

    /// <summary>Daily treasury summary: one row per payment method - in, out, net for that day.</summary>
    public async Task<IReadOnlyList<DailyTreasuryRow>> GetDailyTreasurySummaryAsync(
        DateOnly date, CancellationToken ct = default)
    {
        var methods = (await catalog.ListPaymentMethodsAsync(ct)).ToDictionary(m => m.Id, m => m.Name);
        var rows = methods.Keys.ToDictionary(id => id, id => (In: Money.Zero, Pay: Money.Zero, Exp: Money.Zero, Inc: Money.Zero, TIn: Money.Zero, TOut: Money.Zero));

        foreach (var p in (await payments.ListPostedAsync(null, ct)).Where(p => p.Date == date))
        {
            if (!rows.TryGetValue(p.PaymentMethodId, out var r)) continue;
            rows[p.PaymentMethodId] = p.Direction == PaymentDirection.Receipt
                ? (r.In + p.Amount, r.Pay, r.Exp, r.Inc, r.TIn, r.TOut)
                : (r.In, r.Pay + p.Amount, r.Exp, r.Inc, r.TIn, r.TOut);
        }

        foreach (var e in await expenses.ListAsync(date, date, ct: ct))
        {
            if (!rows.TryGetValue(e.PaymentMethodId, out var r)) continue;
            rows[e.PaymentMethodId] = (r.In, r.Pay, r.Exp + e.Amount, r.Inc, r.TIn, r.TOut);
        }

        if (incomes is not null)
            foreach (var v in await incomes.ListAsync(date, date, ct: ct))
            {
                if (!rows.TryGetValue(v.PaymentMethodId, out var r)) continue;
                rows[v.PaymentMethodId] = (r.In, r.Pay, r.Exp, r.Inc + v.Amount, r.TIn, r.TOut);
            }

        if (transfers is not null)
            foreach (var t in await transfers.ListAsync(date, date, ct))
            {
                if (rows.TryGetValue(t.FromMethodId, out var rf))
                    rows[t.FromMethodId] = (rf.In, rf.Pay, rf.Exp, rf.Inc, rf.TIn, rf.TOut + t.Amount);
                if (rows.TryGetValue(t.ToMethodId, out var rt))
                    rows[t.ToMethodId] = (rt.In, rt.Pay, rt.Exp, rt.Inc, rt.TIn + t.Amount, rt.TOut);
            }

        return rows
            .Select(kv => new DailyTreasuryRow(
                kv.Key, methods[kv.Key], kv.Value.In, kv.Value.Pay, kv.Value.Exp, kv.Value.Inc,
                kv.Value.TIn, kv.Value.TOut,
                kv.Value.In + kv.Value.Inc + kv.Value.TIn - kv.Value.Pay - kv.Value.Exp - kv.Value.TOut))
            .ToList();
    }

    /// <summary>
    /// Sales and gross profit by period (RPT-01/06): revenue from posted invoice lines,
    /// cost from the SaleIssue movements those postings wrote - the cost at sale time
    /// (T-RPT-06a). Sales returns are their own report; this one is gross sales.
    /// </summary>
    public async Task<SalesProfitReport> GetSalesAndProfitAsync(
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var invoices = await salesInvoices.ListAccountingHistoryAsync(ct);
        var zone=await business.ZoneAsync(ct);
        var revenueEvents=new List<AccountingRevenueRow>();
        var unknownEventRows=0;
        var invoiceIds = invoices.Select(i => i.Id).ToHashSet();
        var allSaleCosts = (await stock.ListAllMovementsAsync(ct))
            .Where(m => m.SourceDocType == DocumentKind.SalesInvoice && invoiceIds.Contains(m.SourceDocId)
                && m.MovementType is StockMovementType.SaleIssue or StockMovementType.SaleReturnReceipt)
            .ToList();
        var issueCostByInvoiceProduct = allSaleCosts
            .Where(m => m.MovementType == StockMovementType.SaleIssue && m.UnitCost is not null)
            .GroupBy(m => (m.SourceDocId, m.ProductId))
            .ToDictionary(g => g.Key, g => g.OrderBy(m => m.CreatedAt).ToList());

        var costsByLine = allSaleCosts.Where(m=>m.SourceLineId is not null).ToLookup(m => (m.SourceDocId,m.SourceLineId!.Value));

        var byItem = new Dictionary<Guid, (string Name, long Qty, long Revenue, long Cost, bool CostUnknown)>();

        foreach (var invoice in invoices)
        foreach(var cancellation in invoice.Status==DocumentStatus.Voided ? new[]{false,true} : new[]{false})
        {
            var day=cancellation ? invoice.VoidBusinessDate ?? (invoice.VoidedAt is { } at ? BusinessDateService.DateOf(at,zone) : (DateOnly?)null) : invoice.Date;
            if(day is null || day<from || day>to) continue;
            var sign=cancellation ? -1L : 1L;
            revenueEvents.Add(new(day.Value,DocumentKind.SalesInvoice,invoice.Id,invoice.Number,cancellation ? -invoice.Total : invoice.Total,cancellation,invoice.Status==DocumentStatus.Voided,cancellation && invoice.VoidBusinessDate is null));
            // The customer is charged invoice.Total, not the sum of line totals: allocate the
            // invoice-level discount across lines pro rata, remainder on the largest line.
            var lines = invoice.Lines.OrderByDescending(l => l.LineTotal).ToList();
            var subtotal = lines.Aggregate(0L, (a, l) => a + l.LineTotal.Piastres);
            var discount = subtotal - invoice.Total.Piastres;
            var shares = new Dictionary<Guid, long>();
            long allocated = 0;
            foreach (var l in lines)
            {
                var share = subtotal > 0 ? discount * l.LineTotal.Piastres / subtotal : 0;
                shares[l.Id] = share;
                allocated += share;
            }
            if (lines.Count > 0 && allocated != discount)
                shares[lines[0].Id] += discount - allocated;

            foreach (var line in invoice.Lines)
            {
                byItem.TryGetValue(line.ProductId, out var row);

                long lineCost = 0;
                var costKnown = false;
                var sourceRows=costsByLine[(invoice.Id,line.Id)].ToList();
                var ambiguousEvent=invoice.Status==DocumentStatus.Voided && sourceRows.Any(m=>m.IsCancellation is null);
                var attributed=sourceRows.Where(m=>m.IsCancellation==cancellation || (m.IsCancellation is null && invoice.Status!=DocumentStatus.Voided)).ToList();
                if(ambiguousEvent) unknownEventRows++;
                if (attributed.Count > 0)
                {
                    costKnown = !ambiguousEvent && attributed.All(m => m.UnitCost is not null);
                    if (costKnown)
                        lineCost = attributed.Sum(m => -(m.CostAmount?.Piastres ?? (long)Math.Round(
                            m.BaseQuantity.Thousandths * (decimal)m.UnitCost!.Value.Piastres / 1000m,
                            0, MidpointRounding.AwayFromZero)));
                }
                else if (!ambiguousEvent && !cancellation && issueCostByInvoiceProduct.TryGetValue((invoice.Id, line.ProductId), out var costs) && costs.Count > 0)
                {
                    // one issue movement per posted line; same-product lines match in order
                    var idx = Math.Min(costs.Count - 1,
                        invoice.Lines.Where(l => l.ProductId == line.ProductId && l.LineNo < line.LineNo).Count());
                    var issue = costs[idx];
                    // The movement carries the sealed value of the quantity it took. Take this line's share of
                    // that value, never unit x quantity: a rounded unit price is how DEF-8 leaked 4.00 a return.
                    lineCost = issue.CostAmount is { } sealedAmount && issue.BaseQuantity.Thousandths != 0
                        ? (long)Math.Round(line.BaseQuantity.Thousandths * (decimal)Math.Abs(sealedAmount.Piastres)
                            / Math.Abs(issue.BaseQuantity.Thousandths), 0, MidpointRounding.AwayFromZero)
                        : (long)Math.Round(issue.UnitCost!.Value.Piastres * line.BaseQuantity.Thousandths / 1000m,
                            0, MidpointRounding.AwayFromZero);
                    costKnown = true;
                }

                byItem[line.ProductId] = (
                    line.ProductName,
                    row.Qty + sign*line.BaseQuantity.Thousandths,
                    row.Revenue + sign*(line.LineTotal.Piastres - shares[line.Id]),
                    row.Cost + lineCost,
                    row.CostUnknown || !costKnown);
            }
        }

        var items = byItem
            .Select(kv =>
            {
                var revenue = Money.FromPiastres(kv.Value.Revenue);
                var cost = Money.FromPiastres(kv.Value.Cost);
                // unknown cost must never read as free goods: profit shows 0 with the flag on
                var profit = kv.Value.CostUnknown ? Money.Zero : revenue - cost;
                double? margin = kv.Value.CostUnknown || revenue.IsZero
                    ? null
                    : (double)(profit.Piastres / (decimal)revenue.Piastres);
                return new SalesProfitItemRow(
                    kv.Key, kv.Value.Name, Quantity.FromThousandths(kv.Value.Qty),
                    revenue, cost, profit, margin, kv.Value.CostUnknown);
            })
            .OrderByDescending(r => r.Revenue)
            .ToList();

        // DEF-95: every total sums known-cost rows, so Revenue - Cost == Profit always;
        // unknown-cost revenue is reported separately, never inside the profit arithmetic.
        var known = items.Where(r => !r.CostUnknown).ToList();
        var varianceEvents=new List<AccountingRevenueRow>();
        if(purchaseReturns is not null)
        foreach(var r in await purchaseReturns.ListAccountingHistoryAsync(ct))
        {
            if(r.ValuationVariance.IsZero) continue;
            varianceEvents.Add(new(r.Date,DocumentKind.PurchaseReturn,r.Id,r.Number,r.ValuationVariance,false,r.Status==DocumentStatus.Voided,false));
            if(r.Status==DocumentStatus.Voided && r.VoidedAt is { } at)
                varianceEvents.Add(new(r.VoidBusinessDate ?? BusinessDateService.DateOf(at,zone),DocumentKind.PurchaseReturn,r.Id,r.Number,-r.ValuationVariance,true,true,r.VoidBusinessDate is null));
        }
        var periodVariance=varianceEvents.Where(r=>r.Date>=from && r.Date<=to).ToList();
        return new SalesProfitReport(
            Money.FromPiastres(known.Sum(r => r.Revenue.Piastres)),
            Money.FromPiastres(known.Sum(r => r.Cost.Piastres)),
            Money.FromPiastres(known.Sum(r => r.Profit.Piastres)),
            Money.FromPiastres(items.Where(r => r.CostUnknown).Sum(r => r.Revenue.Piastres)),
            items,
            periodVariance.Aggregate(Money.Zero,(sum,r)=>sum+r.Amount), revenueEvents, unknownEventRows, periodVariance);
    }

    /// <summary>Stock valuation: per product and warehouse from a replay of the movement ledger (RPT-07 companion).</summary>
    public async Task<IReadOnlyList<StockValuationRow>> GetStockValuationAsync(
        Guid? warehouseId = null, CancellationToken ct = default)
    {
        var products = (await catalog.ListProductsAsync(ct)).ToDictionary(p => p.Id);
        var warehouses = (await catalog.ListWarehousesAsync(ct)).ToDictionary(w => w.Id, w => w.Name);

        return (await stock.ListAllMovementsAsync(ct))
            .Where(m => warehouseId == null || m.WarehouseId == warehouseId)
            .GroupBy(m => (m.ProductId, m.WarehouseId))
            .Select(g =>
            {
                var position = StockLedger.Replay(g.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt));
                var product = products.GetValueOrDefault(g.Key.ProductId);
                return new StockValuationRow(
                    g.Key.ProductId, product?.Code ?? string.Empty, product?.Name ?? string.Empty,
                    g.Key.WarehouseId, warehouses.GetValueOrDefault(g.Key.WarehouseId) ?? string.Empty,
                    position.QuantityOnHand, position.AverageCost, position.StockValue, position.CostUnknown);
            })
            // PO (archived items): valuation keeps an archived product while it has stock on hand; a zero row is noise.
            .Where(r =>
            {
                var product = products.GetValueOrDefault(r.ProductId);
                return product is null || product.IsActive || r.OnHand.Thousandths != 0;
            })
            .OrderByDescending(r => r.StockValue)
            .ToList();
    }

    /// <summary>RPT-05: every in/out movement of a product with source and running balance (INV-02: balance = sum of movements).</summary>
    public async Task<IReadOnlyList<ItemMovementRow>> GetItemMovementsAsync(
        Guid productId, Guid? warehouseId = null, CancellationToken ct = default)
    {
        var warehouses = (await catalog.ListWarehousesAsync(ct)).ToDictionary(w => w.Id, w => w.Name);
        var movements = (await stock.ListAllMovementsAsync(ct))
            .Where(m => m.ProductId == productId)
            .Where(m => warehouseId == null || m.WarehouseId == warehouseId)
            .OrderBy(m => m.Date).ThenBy(m => m.CreatedAt)
            .ToList();

        var zone=await business.ZoneAsync(ct);
        var rows = new List<ItemMovementRow>();
        var running = Quantity.Zero;
        foreach (var m in movements)
        {
            running += m.BaseQuantity;
            rows.Add(new ItemMovementRow(
                m.Date, m.MovementType, m.SourceDocType, m.SourceDocId,
                m.WarehouseId, warehouses.GetValueOrDefault(m.WarehouseId) ?? string.Empty,
                m.BaseQuantity, m.UnitCost, m.CostUnknown, running, m.BusinessDate ?? BusinessDateService.DateOf(m.Date,zone), m.BusinessDate is null, m.IsCancellation));
        }
        return rows;
    }

    /// <summary>RPT-02: purchases over a period - grand total, per item and per supplier.</summary>
    public async Task<PurchasesReport> GetPurchasesAsync(
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        var invoices = (await purchaseInvoices.ListPostedAsync(ct: ct))
            .Where(i => i.Date >= from && i.Date <= to)
            .ToList();
        var withLines = new List<Domain.Entities.Invoices.PurchaseInvoice>();
        foreach (var i in invoices)
            withLines.Add((await purchaseInvoices.GetWithLinesAsync(i.Id, ct))!);

        var byItem = withLines
            .SelectMany(i => i.Lines)
            .GroupBy(l => (l.ProductId, l.ProductName))
            .Select(g => new PurchasesByItemRow(
                g.Key.ProductId, g.Key.ProductName,
                Quantity.FromThousandths(g.Sum(l => l.BaseQuantity.Thousandths)),
                g.Aggregate(Money.Zero, (sum, l) => sum + l.LineTotal)))
            .OrderByDescending(r => r.Amount)
            .ToList();

        var bySupplier = invoices
            .Where(i => i.SupplierId is not null)
            .GroupBy(i => i.SupplierId!.Value)
            .Select(g => new PurchasesBySupplierRow(
                g.Key, parties.GetValueOrDefault(g.Key) ?? string.Empty, g.Count(),
                g.Aggregate(Money.Zero, (sum, i) => sum + i.GrandTotal)))
            .OrderByDescending(r => r.Amount)
            .ToList();

        return new PurchasesReport(
            invoices.Aggregate(Money.Zero, (sum, i) => sum + i.GrandTotal), byItem, bySupplier);
    }

    /// <summary>RPT-12 (PAY-04): open installments - covered from the invoice's paid amount,
    /// earliest first; overdue when the due date passed and it is not fully covered (T-PAY-04a).</summary>
    public async Task<IReadOnlyList<DueInstallmentRow>> GetDueInstallmentsAsync(DateOnly asOf, CancellationToken ct = default)
    {
        if (installmentRepo is null) return [];
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        var invoices = (await salesInvoices.ListPostedAsync(ct: ct)).ToDictionary(i => i.Id);
        var rows = new List<DueInstallmentRow>();

        // Stage 6 (T6): what came back off the invoice is no longer owed, so it covers installments the
        // same way money paid does - a return must not leave the customer asked for the full schedule.
        var returnedByInvoice = salesReturns is null
            ? new Dictionary<Guid, Money>()
            : (await salesReturns.ListPostedAsync(null, ct)).Where(r => r.SalesInvoiceId is not null)
                .GroupBy(r => r.SalesInvoiceId!.Value)
                .ToDictionary(g => g.Key, g => g.Aggregate(Money.Zero, (sum, r) => sum + r.Total));

        foreach (var group in (await installmentRepo.ListAllAsync(ct)).GroupBy(i => i.SalesInvoiceId))
        {
            if (!invoices.TryGetValue(group.Key, out var invoice)) continue;
            var covered = invoice.PaidAmount + returnedByInvoice.GetValueOrDefault(group.Key, Money.Zero);
            foreach (var inst in group.OrderBy(i => i.InstallmentNo))
            {
                var applied = covered >= inst.Amount ? inst.Amount : covered;
                covered -= applied;
                var outstanding = inst.Amount - applied;
                if (outstanding <= Money.Zero) continue;
                rows.Add(new DueInstallmentRow(
                    inst.Id, inst.SalesInvoiceId, invoice.Number, invoice.CustomerId,
                    invoice.CustomerId is { } cid ? parties.GetValueOrDefault(cid) ?? string.Empty : string.Empty,
                    inst.InstallmentNo, inst.DueDate, inst.Amount, outstanding,
                    Math.Max(0, asOf.DayNumber - inst.DueDate.DayNumber)));
            }
        }
        return rows.OrderBy(r => r.DueDate).ToList();
    }

    /// <summary>BAT-03/RPT-11: batches with stock expiring within the window, plus already expired (T-BAT-03a).</summary>
    public async Task<IReadOnlyList<ExpiringBatchRow>> GetExpiringBatchesAsync(
        DateOnly asOf, int withinDays = 90, CancellationToken ct = default)
    {
        var products = (await catalog.ListProductsAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        var onHand = (await stock.ListAllMovementsAsync(ct))
            .Where(m => m.BatchId is not null)
            .GroupBy(m => m.BatchId!.Value)
            .ToDictionary(g => g.Key, g => Quantity.FromThousandths(g.Sum(m => m.BaseQuantity.Thousandths)));

        var rows = new List<ExpiringBatchRow>();
        foreach (var (batchId, qty) in onHand.Where(kv => kv.Value > Quantity.Zero))
        {
            var batch = await stock.GetBatchAsync(batchId, ct);
            if (batch?.ExpiryDate is not { } expiry) continue;
            var daysLeft = expiry.DayNumber - asOf.DayNumber;
            if (daysLeft > withinDays) continue;
            rows.Add(new ExpiringBatchRow(
                batchId, batch.ProductId, products.GetValueOrDefault(batch.ProductId) ?? string.Empty,
                batch.BatchNo, expiry, qty, daysLeft, daysLeft < 0));
        }
        return rows.OrderBy(r => r.ExpiryDate).ToList();
    }

    /// <summary>RPT-09: income statement - revenue, COGS from the movement ledger, expenses, other income.</summary>
    public async Task<IncomeStatement> GetIncomeStatementAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var history = await BuildRevenueHistoryAsync(ct);
        var periodHistory=history.Where(r=>r.Date>=from && r.Date<=to).OrderBy(r=>r.Date).ThenBy(r=>r.IsCancellation).ToList();
        var revenue=periodHistory.Where(r=>r.Kind==DocumentKind.SalesInvoice).Aggregate(Money.Zero,(sum,r)=>sum+r.Amount);
        var returns=-periodHistory.Where(r=>r.Kind==DocumentKind.SalesReturn).Aggregate(Money.Zero,(sum,r)=>sum+r.Amount);

        var cogs = Money.Zero;
        var stockLoss = Money.Zero;
        var approximateDateRows = 0;
        var cogsZone = await business.ZoneAsync(ct);
        foreach (var m in await stock.ListAllMovementsAsync(ct))
        {
            var d = m.BusinessDate ?? BusinessDateService.DateOf(m.Date, cogsZone);
            if (d < from || d > to) continue;
            if (m.BusinessDate is null && m.MovementType is StockMovementType.SaleIssue or StockMovementType.SaleReturnReceipt) approximateDateRows++;
            var lineCost = m.CostAmount is { } total ? -total : m.UnitCost is not { } unitCost
                ? Money.Zero
                : Money.FromPiastres((long)Math.Round(
                    -m.BaseQuantity.Thousandths / 1000m * unitCost.Piastres, 0, MidpointRounding.AwayFromZero));
            // SaleIssue (qty negative) contributes +cost; SaleReturnReceipt (qty positive) -cost.
            if (m.MovementType is StockMovementType.SaleIssue or StockMovementType.SaleReturnReceipt)
                cogs += lineCost;
            // DEF-5: a counted shortage takes value out of the stock and is a loss of the period; it is
            // not cost of goods sold, so it gets its own line instead of quietly missing from the profit.
            else if (m.MovementType == StockMovementType.StockAdjustment && m.BaseQuantity.IsNegative)
                stockLoss += lineCost;   // lineCost is already the positive cost of the quantity that left
        }

        var expenseTotal = (await expenses.ListAsync(from, to, ct: ct))
            .Aggregate(Money.Zero, (sum, e) => sum + e.Amount);
        var otherIncome = incomes is null
            ? Money.Zero
            : (await incomes.ListAsync(from, to, ct: ct))
                .Aggregate(Money.Zero, (sum, v) => sum + v.Amount);

        var netRevenue = revenue - returns;
        var gross = netRevenue - cogs;
        return new IncomeStatement(
            revenue, returns, netRevenue, cogs, gross, expenseTotal, otherIncome,
            gross - expenseTotal + otherIncome - stockLoss,
            approximateDateRows + periodHistory.Count(r=>r.ApproximateDate), periodHistory, stockLoss);
    }

    // ---- Home-screen profit card ----

    /// <summary>
    /// The profit card's figures for a period, computed live from posted documents and the movement
    /// ledger (nothing estimated), plus the same figures for the period of equal length immediately
    /// before it and the percent change between the two.
    /// </summary>
    public async Task<ProfitSummary> GetProfitSummaryAsync(
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        // A reversed range holds no money; the previous window of a reversed range would be nonsense.
        if (to < from)
            return new ProfitSummary(EmptyPeriod(from, to), EmptyPeriod(from, to), null, null, Money.Zero);

        var invoices = await salesInvoices.ListAccountingHistoryAsync(ct);
        var returns = salesReturns is null
            ? new List<Domain.Entities.Returns.SalesReturn>()
            : (await salesReturns.ListAccountingHistoryAsync(ct)).ToList();
        var zone = await business.ZoneAsync(ct);
        var history = BuildRevenueHistory(invoices, salesReturns is null ? null : returns, zone);

        var movements = await stock.ListAllMovementsAsync(ct);
        // The cost rows a document line wrote: the issue it stamped (and, on a void, its receipt).
        var costRows = movements
            .Where(m => m.MovementType is StockMovementType.SaleIssue or StockMovementType.SaleReturnReceipt)
            .ToLookup(m => (m.SourceDocId, m.SourceLineId));
        var unknownByInvoice = UnknownCostParts(invoices, costRows);
        var unknownByReturn = UnknownCostParts(returns, costRows);

        // The previous window is the same number of days and ends the day before the period starts.
        // DayNumber arithmetic, clamped, so an extreme first date can never throw on the card.
        var length = to.DayNumber - from.DayNumber + 1;
        var previousToNumber = Math.Max(from.DayNumber - 1, DateOnly.MinValue.DayNumber);
        var previousFromNumber = Math.Max(previousToNumber - (length - 1), DateOnly.MinValue.DayNumber);
        var previousFrom = DateOnly.FromDayNumber(previousFromNumber);
        var previousTo = DateOnly.FromDayNumber(previousToNumber);
        var current = new ProfitPeriodAccumulator();
        var previous = new ProfitPeriodAccumulator();

        ProfitPeriodAccumulator? Bucket(DateOnly day) =>
            day >= from && day <= to ? current
            : day >= previousFrom && day <= previousTo ? previous
            : null;

        foreach (var row in history)
        {
            var bucket = Bucket(row.Date);
            if (bucket is null) continue;
            if (row.ApproximateDate) bucket.ApproximateRows++;
            if (row.Kind == DocumentKind.SalesInvoice) bucket.Sales += row.Amount.Piastres;
            else bucket.Returns += -row.Amount.Piastres;

            var parts = row.Kind == DocumentKind.SalesInvoice ? unknownByInvoice : unknownByReturn;
            if (!parts.TryGetValue(row.DocumentId, out var part)) continue;
            // Same sign as the revenue event, so a void cancels its own set-aside in its own period.
            var sign = row.IsCancellation ? -1L : 1L;
            bucket.Unknown += (row.Kind == DocumentKind.SalesInvoice ? sign : -sign) * part.NetRevenue;
            // Counts describe live documents: a voided one is not a real sale to fix.
            if (row.IsVoided) continue;
            bucket.UnknownLines += part.Lines;
            bucket.ZeroLines += part.ZeroCostLines;
            foreach (var product in part.Products) bucket.UnknownProducts.Add(product);
            foreach (var product in part.ZeroCostProducts) bucket.ZeroProducts.Add(product);
        }

        // Cost of goods sold: the same movement ledger the income statement reads, so the card and the
        // statement never disagree. SaleIssue adds cost, SaleReturnReceipt removes it; a sale whose cost
        // was never recorded contributes nothing here and is set aside above instead.
        foreach (var movement in movements)
        {
            if (movement.MovementType is not (StockMovementType.SaleIssue or StockMovementType.SaleReturnReceipt))
                continue;
            var day = movement.BusinessDate ?? BusinessDateService.DateOf(movement.Date, zone);
            var bucket = Bucket(day);
            if (bucket is null) continue;
            if (movement.BusinessDate is null) bucket.ApproximateRows++;
            bucket.Cogs += movement.CostAmount is { } stamped
                ? -stamped.Piastres
                : movement.UnitCost is { } unitCost
                    ? (long)Math.Round(-movement.BaseQuantity.Thousandths / 1000m * unitCost.Piastres, 0, MidpointRounding.AwayFromZero)
                    : 0L;
        }

        foreach (var expense in await expenses.ListAsync(previousFrom, to, ct: ct))
            (expense.Date >= from ? current : previous).Expenses += expense.Amount.Piastres;

        var otherIncome = incomes is null
            ? Money.Zero
            : (await incomes.ListAsync(from, to, ct: ct)).Aggregate(Money.Zero, (sum, v) => sum + v.Amount);

        var currentPeriod = current.ToPeriod(from, to);
        var previousPeriod = previous.ToPeriod(previousFrom, previousTo);
        return new ProfitSummary(
            currentPeriod, previousPeriod,
            ChangePercent(currentPeriod.NetProfit, previousPeriod.NetProfit),
            ChangePercent(currentPeriod.Sales, previousPeriod.Sales),
            otherIncome,
            current.ApproximateRows);
    }

    private static ProfitPeriod EmptyPeriod(DateOnly from, DateOnly to) =>
        new(from, to, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, 0, 0, Money.Zero, 0, 0);

    /// <summary>Percent change against the previous period, rounded to two decimals. Null when there is nothing to compare with.</summary>
    private static double? ChangePercent(Money current, Money previous) =>
        previous.IsZero
            ? null
            : Math.Round((current.Piastres - previous.Piastres) * 100d / Math.Abs((double)previous.Piastres), 2);

    /// <summary>Running totals for one period of the profit card.</summary>
    private sealed class ProfitPeriodAccumulator
    {
        public long Sales, Returns, Cogs, Expenses, Unknown;
        public int UnknownLines, ZeroLines, ApproximateRows;
        public readonly HashSet<Guid> UnknownProducts = [], ZeroProducts = [];

        public ProfitPeriod ToPeriod(DateOnly from, DateOnly to) => new(
            from, to,
            Money.FromPiastres(Sales), Money.FromPiastres(Returns),
            Money.FromPiastres(Cogs), Money.FromPiastres(Expenses),
            Money.FromPiastres(Sales - Returns - Cogs - Expenses - Unknown),
            UnknownProducts.Count, UnknownLines, Money.FromPiastres(Unknown),
            ZeroProducts.Count, ZeroLines);
    }

    /// <summary>Revenue of the lines of one document whose cost was never recorded, and of those sold at a recorded zero cost.</summary>
    private sealed record UnknownCostPart(
        int Lines, long NetRevenue, IReadOnlyList<Guid> Products,
        int ZeroCostLines, IReadOnlyList<Guid> ZeroCostProducts);

    /// <summary>Per-document split of the lines whose cost is missing (set aside) or recorded as zero (flagged only).</summary>
    private sealed class UnknownCostAccumulator
    {
        private int _lines, _zeroLines;
        private long _netRevenue;
        private readonly HashSet<Guid> _products = [], _zeroProducts = [];

        public bool Any => _lines > 0 || _zeroLines > 0;

        public void Add(Guid productId, long netRevenue, IEnumerable<StockMovement> rows)
        {
            // The original posting rows; a void's reversal says nothing new about the cost.
            var originals = rows.Where(m => m.IsCancellation != true).ToList();
            if (originals.Count == 0) return;
            if (originals.Any(m => m.UnitCost is null))
            {
                _lines++;
                _netRevenue += netRevenue;
                _products.Add(productId);
            }
            else if (originals.All(m => m.UnitCost!.Value.IsZero))
            {
                _zeroLines++;
                _zeroProducts.Add(productId);
            }
        }

        public UnknownCostPart ToPart() =>
            new(_lines, _netRevenue, _products.ToList(), _zeroLines, _zeroProducts.ToList());
    }

    /// <summary>Sales invoices: the customer pays the invoice total, so the header discount is spread over the lines first.</summary>
    private static Dictionary<Guid, UnknownCostPart> UnknownCostParts(
        IEnumerable<Domain.Entities.Invoices.SalesInvoice> invoices,
        ILookup<(Guid DocId, Guid? LineId), StockMovement> costRows)
    {
        var result = new Dictionary<Guid, UnknownCostPart>();
        foreach (var invoice in invoices)
        {
            var lines = invoice.Lines.OrderBy(l => l.LineNo).ToList();
            if (lines.Count == 0) continue;
            var shares = InvoicePricing.DistributeInvoiceDiscount(
                invoice.DiscountAmount, lines.Select(l => l.LineTotal).ToList());
            var accumulator = new UnknownCostAccumulator();
            for (var i = 0; i < lines.Count; i++)
                accumulator.Add(lines[i].ProductId, lines[i].LineTotal.Piastres - shares[i].Piastres,
                    costRows[(invoice.Id, lines[i].Id)]);
            if (accumulator.Any) result[invoice.Id] = accumulator.ToPart();
        }
        return result;
    }

    /// <summary>Sales returns: each line already carries its share of the source invoice's header discount.</summary>
    private static Dictionary<Guid, UnknownCostPart> UnknownCostParts(
        IEnumerable<Domain.Entities.Returns.SalesReturn> returns,
        ILookup<(Guid DocId, Guid? LineId), StockMovement> costRows)
    {
        var result = new Dictionary<Guid, UnknownCostPart>();
        foreach (var ret in returns)
        {
            var accumulator = new UnknownCostAccumulator();
            foreach (var line in ret.Lines)
                accumulator.Add(line.ProductId, line.LineTotal.Piastres - line.InvoiceDiscountShare.Piastres,
                    costRows[(ret.Id, line.Id)]);
            if (accumulator.Any) result[ret.Id] = accumulator.ToPart();
        }
        return result;
    }

    /// <summary>
    /// Every revenue event of the shop (sales invoices and sales returns), void-aware: a voided document
    /// contributes its total on its own date and the negative on the void's business date, so a period only
    /// shows the money that belongs to it (RPT-09 convention).
    /// </summary>
    private async Task<List<AccountingRevenueRow>> BuildRevenueHistoryAsync(CancellationToken ct)
    {
        var zone = await business.ZoneAsync(ct);
        var invoices = await salesInvoices.ListAccountingHistoryAsync(ct);
        var returns = salesReturns is null
            ? null
            : (IEnumerable<Domain.Entities.Returns.SalesReturn>)await salesReturns.ListAccountingHistoryAsync(ct);
        return BuildRevenueHistory(invoices, returns, zone);
    }

    private static List<AccountingRevenueRow> BuildRevenueHistory(
        IEnumerable<Domain.Entities.Invoices.SalesInvoice> invoices,
        IEnumerable<Domain.Entities.Returns.SalesReturn>? returns,
        TimeZoneInfo zone)
    {
        var history = new List<AccountingRevenueRow>();
        foreach (var i in invoices)
        {
            history.Add(new(i.Date,DocumentKind.SalesInvoice,i.Id,i.Number,i.Total,false,i.Status==DocumentStatus.Voided,false));
            if(i.Status==DocumentStatus.Voided && i.VoidedAt is { } at)
                history.Add(new(i.VoidBusinessDate ?? BusinessDateService.DateOf(at,zone),DocumentKind.SalesInvoice,i.Id,i.Number,-i.Total,true,true,i.VoidBusinessDate is null));
        }
        if(returns is not null)
        foreach(var r in returns)
        {
            history.Add(new(r.Date,DocumentKind.SalesReturn,r.Id,r.Number,-r.Total,false,r.Status==DocumentStatus.Voided,false));
            if(r.Status==DocumentStatus.Voided && r.VoidedAt is { } at)
                history.Add(new(r.VoidBusinessDate ?? BusinessDateService.DateOf(at,zone),DocumentKind.SalesReturn,r.Id,r.Number,r.Total,true,true,r.VoidBusinessDate is null));
        }
        return history;
    }

    /// <summary>RPT-09: simplified balance sheet - what the shop owns vs what it owes; equity balances.</summary>
    public async Task<BalanceSheet> GetBalanceSheetAsync(DateOnly asOf, CancellationToken ct = default)
    {
        var methods = await catalog.ListPaymentMethodsAsync(ct);
        var cashAndBanks = Money.Zero;
        foreach (var m in methods.Where(m => m.IsActive))
        {
            var inSum = Money.Zero; var outSum = Money.Zero;
            foreach (var p in (await payments.ListPostedAsync(null, ct)).Where(p => p.PaymentMethodId == m.Id && p.Date <= asOf))
            {
                if (p.Direction == PaymentDirection.Receipt) inSum += p.Amount; else outSum += p.Amount;
            }
            foreach (var e in (await expenses.ListAsync(null, asOf, ct: ct)).Where(e => e.PaymentMethodId == m.Id))
                outSum += e.Amount;
            if (incomes is not null)
                foreach (var v in (await incomes.ListAsync(null, asOf, ct: ct)).Where(v => v.PaymentMethodId == m.Id))
                    inSum += v.Amount;
            if (transfers is not null)
                foreach (var t in await transfers.ListAsync(null, asOf, ct))
                {
                    if (t.ToMethodId == m.Id) inSum += t.Amount;
                    if (t.FromMethodId == m.Id) outSum += t.Amount;
                }
            cashAndBanks += inSum - outSum;
        }

        var inventory = (await GetStockValuationAsync(ct: ct))
            .Aggregate(Money.Zero, (sum, r) => sum + r.StockValue);

        var receivables = Money.Zero; var payables = Money.Zero;
        foreach (var party in await catalog.ListPartiesAsync(ct))
        {
            var balance = await ledger.GetBalanceAsync(party.Id, ct);
            if (party.Type == PartyType.Customer && balance > Money.Zero) receivables += balance;
            if (party.Type == PartyType.Supplier && balance < Money.Zero) payables += -balance;
        }

        var chequesPending = (await cheques.ListAsync(direction: ChequeDirection.Incoming, status: ChequeStatus.Pending, ct: ct))
            .Aggregate(Money.Zero, (sum, c) => sum + c.Amount);

        var assets = cashAndBanks + inventory + receivables + chequesPending;
        return new BalanceSheet(
            cashAndBanks, inventory, receivables, chequesPending,
            assets, payables, payables, assets - payables);
    }

    /// <summary>LED-03: aging of open invoices. Basis per DEF-16: due date when set, otherwise invoice date.</summary>
    public async Task<DebtAgingReport> GetDebtAgingAsync(DateOnly asOf, CancellationToken ct = default)
    {
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id);
        var rows = new List<DebtAgingRow>();

        // Stage 6 (T5/D3): what came back belongs off the invoice, exactly as the statement credits it.
        var returnedOnSales = salesReturns is null
            ? new Dictionary<Guid, Money>()
            : (await salesReturns.ListPostedAsync(null, ct)).Where(r => r.SalesInvoiceId is not null)
                .GroupBy(r => r.SalesInvoiceId!.Value)
                .ToDictionary(g => g.Key, g => g.Aggregate(Money.Zero, (sum, r) => sum + r.Total));
        var returnedOnPurchases = purchaseReturns is null
            ? new Dictionary<Guid, Money>()
            : (await purchaseReturns.ListPostedAsync(null, ct)).Where(r => r.PurchaseInvoiceId is not null)
                .GroupBy(r => r.PurchaseInvoiceId!.Value)
                .ToDictionary(g => g.Key, g => g.Aggregate(Money.Zero, (sum, r) => sum + r.Total));

        foreach (var invoice in await salesInvoices.ListPostedAsync(ct: ct))
        {
            var outstanding = InvoiceBalances.Remaining(invoice.Total,
                await payments.GetAllocatedTotalAsync(DocumentKind.SalesInvoice, invoice.Id, ct),
                returnedOnSales.GetValueOrDefault(invoice.Id, Money.Zero));
            if (outstanding <= Money.Zero || invoice.CustomerId is not { } customerId)
                continue;
            rows.Add(BuildAgingRow(customerId, DocumentKind.SalesInvoice, invoice.Id, invoice.Number,
                invoice.Date, invoice.DueDate, outstanding, isCustomer: true, parties, asOf));
        }

        foreach (var invoice in await purchaseInvoices.ListPostedAsync(ct: ct))
        {
            var outstanding = InvoiceBalances.Remaining(invoice.GrandTotal,
                await payments.GetAllocatedTotalAsync(DocumentKind.PurchaseInvoice, invoice.Id, ct),
                returnedOnPurchases.GetValueOrDefault(invoice.Id, Money.Zero));
            if (outstanding <= Money.Zero || invoice.SupplierId is not { } supplierId)
                continue;
            rows.Add(BuildAgingRow(supplierId, DocumentKind.PurchaseInvoice, invoice.Id, invoice.Number,
                invoice.Date, invoice.DueDate, outstanding, isCustomer: false, parties, asOf));
        }

        // Stage 6 (D3): PartyLedgerService is the reference. Whatever the statement counts that is not
        // tied to one invoice gets its own row here, so a party's aging rows add up to its statement
        // balance to the piastre instead of leaving the opening balance and unallocated vouchers out.
        var partiesById = parties;
        foreach (var ob in await catalog.ListAllOpeningBalancesAsync(ct))
        {
            if (!partiesById.TryGetValue(ob.PartyId, out var party)) continue;
            var isCustomer = party.Type != PartyType.Supplier;
            var signed = ob.Side == BalanceSide.Debit ? ob.Amount : -ob.Amount;
            var outstanding = isCustomer ? signed : -signed;
            if (outstanding.IsZero) continue;
            rows.Add(BuildAgingRow(ob.PartyId, isCustomer ? DocumentKind.SalesInvoice : DocumentKind.PurchaseInvoice,
                Guid.Empty, "رصيد افتتاحي", ob.Date, null, outstanding, isCustomer, partiesById, asOf));
        }

        foreach (var voucher in await payments.ListPostedAsync(null, ct))
        {
            if (voucher.UnallocatedAmount.IsZero) continue;
            if (!partiesById.TryGetValue(voucher.PartyId, out var party)) continue;
            var isCustomer = party.Type != PartyType.Supplier;
            var signed = voucher.Direction == PaymentDirection.Receipt ? -voucher.UnallocatedAmount : voucher.UnallocatedAmount;
            var outstanding = isCustomer ? signed : -signed;
            if (outstanding.IsZero) continue;
            rows.Add(BuildAgingRow(voucher.PartyId, isCustomer ? DocumentKind.SalesInvoice : DocumentKind.PurchaseInvoice,
                Guid.Empty, "سند غير موزّع", voucher.Date, null, outstanding, isCustomer, partiesById, asOf));
        }

        if (salesReturns is not null)
            foreach (var ret in (await salesReturns.ListPostedAsync(null, ct)).Where(r => r.SalesInvoiceId is null))
            {
                if (!partiesById.TryGetValue(ret.CustomerId, out var party)) continue;
                var isCustomer = party.Type != PartyType.Supplier;
                var outstanding = isCustomer ? -ret.Total : ret.Total;
                rows.Add(BuildAgingRow(ret.CustomerId, isCustomer ? DocumentKind.SalesInvoice : DocumentKind.PurchaseInvoice,
                    Guid.Empty, $"مرتجع بيع {ret.Number}", ret.Date, null, outstanding, isCustomer, partiesById, asOf));
            }

        if (purchaseReturns is not null)
            foreach (var ret in (await purchaseReturns.ListPostedAsync(null, ct)).Where(r => r.PurchaseInvoiceId is null))
            {
                if (!partiesById.TryGetValue(ret.SupplierId, out var party)) continue;
                var isCustomer = party.Type != PartyType.Supplier;
                var outstanding = isCustomer ? ret.Total : -ret.Total;
                rows.Add(BuildAgingRow(ret.SupplierId, isCustomer ? DocumentKind.SalesInvoice : DocumentKind.PurchaseInvoice,
                    Guid.Empty, $"مرتجع شراء {ret.Number}", ret.Date, null, outstanding, isCustomer, partiesById, asOf));
            }

        return new DebtAgingReport(
            rows.OrderBy(r => r.PartyName).ThenBy(r => r.InvoiceDate).ToList(),
            Totals(rows.Where(r => r.IsCustomer)),
            Totals(rows.Where(r => !r.IsCustomer)));
    }

    private static DebtAgingRow BuildAgingRow(
        Guid partyId, DocumentKind kind, Guid invoiceId, string? number,
        DateOnly date, DateOnly? dueDate, Money outstanding, bool isCustomer,
        IReadOnlyDictionary<Guid, Domain.Entities.Parties.Party> parties, DateOnly asOf)
    {
        var basis = dueDate ?? date; // DEF-16
        var daysPast = asOf.DayNumber - basis.DayNumber;
        return new DebtAgingRow(
            partyId, parties.GetValueOrDefault(partyId)?.Name ?? string.Empty, isCustomer,
            kind, invoiceId, number, date, dueDate, dueDate is not null,
            Math.Max(daysPast, 0), BucketOf(daysPast), outstanding);
    }

    private static string BucketOf(int daysPast) =>
        daysPast <= 30 ? "0-30" : daysPast <= 60 ? "31-60" : daysPast <= 90 ? "61-90" : "+90";

    private static DebtAgingBuckets Totals(IEnumerable<DebtAgingRow> rows)
    {
        var list = rows.ToList();
        Money Sum(string bucket) => list.Where(r => r.Bucket == bucket).Aggregate(Money.Zero, (sum, r) => sum + r.Outstanding);
        return new DebtAgingBuckets(Sum("0-30"), Sum("31-60"), Sum("61-90"), Sum("+90"));
    }

    /// <summary>RPT-10/INV-09: products below their minimum stock (MinStock set, tracking on).</summary>
    public async Task<IReadOnlyList<LowStockRow>> GetLowStockAsync(CancellationToken ct = default)
    {
        var products = await catalog.ListProductsAsync(ct);
        var onHand = (await stock.ListAllMovementsAsync(ct))
            .GroupBy(m => m.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.BaseQuantity.Thousandths));

        return products
            // PO: low-stock hides archived products.
            .Where(p => p.MinStock is not null && p.IsActive)
            .Select(p =>
            {
                var qty = onHand.GetValueOrDefault(p.Id);
                return new LowStockRow(p.Id, p.Code, p.Name,
                    Quantity.FromThousandths(qty), p.MinStock!.Value);
            })
            .Where(r => r.OnHand < r.MinStock)
            .OrderBy(r => r.OnHand)
            .ToList();
    }

    /// <summary>PO71: preferred top-items contract; summary and visible accounting events travel together.</summary>
    public async Task<TopItemsReport> GetTopItemsWithHistoryAsync(DateOnly from,DateOnly to,int take=10,CancellationToken ct=default)
    {
        var report=await GetSalesAndProfitAsync(from,to,ct);
        var rows=report.ByItem.Select(r=>new TopItemRow(r.ProductId,r.ProductName,r.QuantitySold,r.Revenue))
            .OrderByDescending(r=>r.QuantitySold).Take(take).ToList();
        return new(rows,report.RevenueHistory ?? [],report.UnknownEventAttributionRows);
    }

    /// <summary>Top items by sold quantity in a period (RPT-01 by item, DSH companion).</summary>
    public async Task<IReadOnlyList<TopItemRow>> GetTopItemsAsync(
        DateOnly from, DateOnly to, int take = 10, CancellationToken ct = default)
    {
        var report=await GetSalesAndProfitAsync(from,to,ct);
        return report.ByItem.Select(r=>new TopItemRow(r.ProductId,r.ProductName,r.QuantitySold,r.Revenue))
            .OrderByDescending(r=>r.QuantitySold).Take(take).ToList();
    }
}

/// <summary>Clock stand-in for the default BusinessDateService inside ReportsService, which only converts stored instants and never asks for "now".</summary>
internal sealed class UtcClockForDefaults : ISystemClock
{
    public DateTime UtcNow => DateTime.UtcNow;
    public DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
}
