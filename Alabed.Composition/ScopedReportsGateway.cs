using ReportTable = Alabed.Presentation.Core.Reports.ReportTable;
using Alabed.Domain.Common;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Cheques;
using Alabed.Presentation.Core.Reports;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Composition;

/// <summary>Adapter from the reports screen to ReportsService. Formats each report into a display table. One DI scope per call.</summary>
public sealed class ScopedReportsGateway(IServiceScopeFactory scopes) : IReportsGateway
{
    static string Date(DateOnly d) => d.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, System.Globalization.CultureInfo.InvariantCulture);

    static string BucketAr(string b) => b switch { "0-30" => "0 إلى 30", "31-60" => "31 إلى 60", "61-90" => "61 إلى 90", _ => "أكتر من 90" };

    private static IReadOnlyList<string> HistoryWarnings(int unknown, IEnumerable<AccountingRevenueRow> history)
    {
        var warnings=new List<string>();
        if(unknown>0) warnings.Add(AccountingHistoryDisplay.Unknown(unknown));
        var approximate=history.Count(r=>r.ApproximateDate);
        if(approximate>0) warnings.Add(AccountingHistoryDisplay.Approximate(approximate));
        return warnings;
    }

    public async Task<IReadOnlyList<PartyOption>> AllPartiesAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var all = await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPartiesAsync(ct);
        return all.Where(p => p.IsActive && p.Name != CatalogService.CashCustomerName).OrderBy(p => p.Name).Select(p => new PartyOption(p.Id, p.Name)).ToList();
    }

    public async Task<ReportTable> RunAsync(ReportKind kind, Guid? partyId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var r = s.ServiceProvider.GetRequiredService<ReportsService>();
        switch (kind)
        {
            case ReportKind.PartyStatement:
            {
                var rep = await r.GetPartyStatementAsync(partyId!.Value, from, to, ct);
                var rows = rep.Statement.Entries.Select(e => new[] { Date(e.Date), e.Description, e.DocumentNumber ?? "", Fmt.Money(e.Debit), Fmt.Money(e.Credit), Fmt.Money(e.RunningBalance) }).ToList();
                return new("كشف حساب", ["التاريخ", "البيان", "رقم المستند", "عليه", "له", "الرصيد"], rows,
                    [$"الرصيد النهائي: {Fmt.Money(rep.Statement.FinalBalance)} ج", $"شيكات تحت التحصيل: {Fmt.Money(rep.PendingIncomingCheques)} ج"]);
            }
            case ReportKind.DailyTreasury:
            {
                var list = await r.GetDailyTreasurySummaryAsync(from, ct);
                var rows = list.Select(x => new[] { x.MethodName, Fmt.Money(x.ReceiptsIn), Fmt.Money(x.PaymentsOut), Fmt.Money(x.ExpensesOut), Fmt.Money(x.IncomeIn), Fmt.Money(x.TransferIn), Fmt.Money(x.TransferOut), Fmt.Money(x.Net) }).ToList();
                return new("ملخص الخزينة " + Date(from), ["الخزينة", "قبض", "دفع", "مصروفات", "إيرادات أخرى", "تحويل وارد", "تحويل صادر", "الصافي"], rows, []);
            }
            case ReportKind.SalesProfit:
            {
                var rep = await r.GetSalesAndProfitAsync(from, to, ct);
                const string Unknown = "التكلفة غير معروفة";
                var rows = rep.ByItem.Select(x => x.CostUnknown
                    ? new[] { x.ProductName, Fmt.Qty(x.QuantitySold), Fmt.Money(x.Revenue), Unknown, Unknown, "" }
                    : new[] { x.ProductName, Fmt.Qty(x.QuantitySold), Fmt.Money(x.Revenue), Fmt.Money(x.Cost), Fmt.Money(x.Profit), x.MarginFraction is { } m ? (m * 100).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%" : "" }).ToList();
                var unk = rep.ByItem.Count(x => x.CostUnknown);
                var sum = new List<string> { $"مبيعات الأصناف معروفة التكلفة: {Fmt.Money(rep.TotalRevenue)} ج", $"إجمالي التكلفة: {Fmt.Money(rep.TotalCost)} ج", $"ربح الأصناف المباعة (قبل المرتجعات والمصروفات): {Fmt.Money(rep.GrossProfit)} ج" };
                if (rep.UnknownCostRevenue.Piastres != 0) sum.Add($"مبيعات أصناف تكلفتها غير معروفة: {Fmt.Money(rep.UnknownCostRevenue)} ج");
                if (rep.PurchaseReturnValuationVariance.Piastres != 0)
                {
                    var v = rep.PurchaseReturnValuationVariance.Piastres;
                    sum.Add($"فروق تقييم مرتجعات شراء: {(v < 0 ? "-" : "")}{Fmt.Money(Money.FromPiastres(Math.Abs(v)))} ج");
                }
                if (unk > 0) sum.Add($"{unk} صنف تكلفته غير معروفة ومش داخل في التكلفة والربح");
                return new("ربح الأصناف المباعة (قبل المرتجعات والمصروفات)", ["الصنف", "الكمية", "المبيعات", "التكلفة", "ربح الصنف", "الهامش"], rows, sum,
                    [new("سجل تأثير المبيعات والإلغاءات", (rep.RevenueHistory ?? []).Select(AccountingHistoryDisplay.Row).ToList()),
                     new("سجل فروق تقييم مرتجعات الشراء والإلغاءات", (rep.PurchaseReturnVarianceHistory ?? []).Select(AccountingHistoryDisplay.Row).ToList())],
                    HistoryWarnings(rep.UnknownEventAttributionRows, (rep.RevenueHistory ?? []).Concat(rep.PurchaseReturnVarianceHistory ?? [])));
            }
            case ReportKind.StockValuation:
            {
                var list = await r.GetStockValuationAsync(null, ct);
                var rows = list.Select(x => new[] { x.Code, x.ProductName, x.WarehouseName, Fmt.Qty(x.OnHand), x.AverageCost is { } c ? Fmt.Money(c) : "غير معروفة", Fmt.Money(x.StockValue) }).ToList();
                var total = list.Sum(x => x.StockValue.Piastres);
                var unknown = list.Count(x => x.CostUnknown);
                var sum = new List<string> { $"إجمالي قيمة المخزون: {Fmt.Money(Alabed.Domain.Common.Money.FromPiastres(total))} ج" };
                if (unknown > 0) sum.Add($"{unknown} صنف تكلفته غير معروفة فالقيمة تقريبية");
                return new("قيمة المخزون", ["الكود", "الصنف", "المخزن", "الكمية", "متوسط التكلفة", "القيمة"], rows, sum);
            }
            case ReportKind.LowStock:
            {
                var list = await r.GetLowStockAsync(ct);
                return new("أصناف تحت الحد الأدنى", ["الكود", "الصنف", "الرصيد", "الحد الأدنى"], list.Select(x => new[] { x.Code, x.ProductName, Fmt.Qty(x.OnHand), Fmt.Qty(x.MinStock) }).ToList(), []);
            }
            case ReportKind.PurchasesByItem or ReportKind.PurchasesBySupplier:
            {
                var rep = await r.GetPurchasesAsync(from, to, ct);
                var total = $"إجمالي المشتريات: {Fmt.Money(rep.GrandTotal)} ج";
                return kind == ReportKind.PurchasesByItem
                    ? new("المشتريات حسب الصنف " + Date(from) + " إلى " + Date(to), ["الصنف", "الكمية", "المبلغ"], rep.ByItem.Select(x => new[] { x.ProductName, Fmt.Qty(x.Quantity), Fmt.Money(x.Amount) }).ToList(), [total])
                    : new("المشتريات حسب المورد " + Date(from) + " إلى " + Date(to), ["المورد", "عدد الفواتير", "المبلغ"], rep.BySupplier.Select(x => new[] { x.SupplierName, x.InvoiceCount.ToString(System.Globalization.CultureInfo.InvariantCulture), Fmt.Money(x.Amount) }).ToList(), [total]);
            }
            case ReportKind.DebtAgingCustomers or ReportKind.DebtAgingSuppliers:
            {
                var customers = kind == ReportKind.DebtAgingCustomers;
                var rep = await r.GetDebtAgingAsync(from, ct);
                var rows = rep.Rows.Where(x => x.IsCustomer == customers).Select(x => new[] { x.PartyName, x.Number ?? "", Date(x.InvoiceDate),
                    x.AgeFromDueDate ? Date(x.DueDate!.Value) + " (استحقاق)" : "من تاريخ الفاتورة", x.DaysPast.ToString(System.Globalization.CultureInfo.InvariantCulture), BucketAr(x.Bucket), Fmt.Money(x.Outstanding) }).ToList();
                var b = customers ? rep.CustomerTotals : rep.SupplierTotals;
                var total = b.Days0To30 + b.Days31To60 + b.Days61To90 + b.Over90;
                return new(customers ? "أعمار ديون العملاء " + Date(from) : "أعمار ديون الموردين " + Date(from),
                    [customers ? "العميل" : "المورد", "رقم الفاتورة", "تاريخ الفاتورة", "العمر محسوب من", "أيام التأخير", "الفئة", "المتبقي"], rows,
                    [$"0 إلى 30 يوم (ومعاها اللي لسه ما حلش): {Fmt.Money(b.Days0To30)} ج", $"31 إلى 60 يوم: {Fmt.Money(b.Days31To60)} ج",
                     $"61 إلى 90 يوم: {Fmt.Money(b.Days61To90)} ج", $"أكتر من 90 يوم: {Fmt.Money(b.Over90)} ج", $"الإجمالي: {Fmt.Money(total)} ج"]);
            }
            case ReportKind.DueInstallments:
            {
                var list = await r.GetDueInstallmentsAsync(from, ct);
                var rows = list.Select(x => new[] { x.CustomerName, x.InvoiceNumber ?? "", x.InstallmentNo.ToString(System.Globalization.CultureInfo.InvariantCulture), Date(x.DueDate), Fmt.Money(x.Amount), Fmt.Money(x.Outstanding),
                    x.DaysOverdue > 0 ? $"متأخر {x.DaysOverdue} يوم" : "لسه ما حلش" }).ToList();
                var overdue = list.Where(x => x.DaysOverdue > 0).Sum(x => x.Outstanding.Piastres);
                return new("الأقساط المستحقة " + Date(from), ["العميل", "رقم الفاتورة", "القسط", "تاريخ الاستحقاق", "قيمة القسط", "المتبقي", "الحالة"], rows,
                    [$"إجمالي المتبقي: {Fmt.Money(Money.FromPiastres(list.Sum(x => x.Outstanding.Piastres)))} ج", $"منه متأخر: {Fmt.Money(Money.FromPiastres(overdue))} ج"]);
            }
            case ReportKind.IncomeStatement:
            {
                var i = await r.GetIncomeStatementAsync(from, to, ct);
                string[][] rows =
                [
                    ["المبيعات", Fmt.Money(i.Revenue)], ["مرتجعات المبيعات", Fmt.Money(i.SalesReturns)], ["صافي المبيعات", Fmt.Money(i.NetRevenue)],
                    ["تكلفة البضاعة المباعة", Fmt.Money(i.CostOfGoodsSold)], ["مجمل الربح", Fmt.Money(i.GrossProfit)],
                    ["المصروفات", Fmt.Money(i.Expenses)], ["إيرادات أخرى", Fmt.Money(i.OtherIncome)], ["صافي الربح", Fmt.Money(i.NetProfit)],
                ];
                return new("قائمة الدخل " + Date(from) + " إلى " + Date(to), ["البند", "المبلغ (ج)"], rows, [i.NetProfit.Piastres < 0 ? $"خسارة الفترة: {Fmt.Money(Money.FromPiastres(-i.NetProfit.Piastres))} ج" : $"ربح الفترة: {Fmt.Money(i.NetProfit)} ج"], [new("سجل المبيعات والمرتجعات والإلغاءات", (i.RevenueHistory ?? []).Select(AccountingHistoryDisplay.Row).ToList())], i.ApproximateBusinessDateRows > 0 ? [AccountingHistoryDisplay.Approximate(i.ApproximateBusinessDateRows)] : []);
            }
            case ReportKind.BalanceSheet:
            {
                var b = await r.GetBalanceSheetAsync(from, ct);
                string[][] rows =
                [
                    ["الخزينة والبنوك", Fmt.Money(b.CashAndBanks)], ["المخزون", Fmt.Money(b.Inventory)], ["مديونيات العملاء", Fmt.Money(b.CustomerReceivables)], ["شيكات تحت التحصيل", Fmt.Money(b.ChequesUnderCollection)],
                    ["إجمالي اللي عندنا", Fmt.Money(b.TotalAssets)], ["مستحقات الموردين", Fmt.Money(b.SupplierPayables)], ["إجمالي اللي علينا", Fmt.Money(b.TotalLiabilities)], ["رأس المال والنتيجة المتراكمة", Fmt.Money(b.Equity)],
                ];
                return new("الميزانية المبسطة " + Date(from), ["البند", "المبلغ (ج)"], rows, ["رأس المال هو الفرق بين اللي عندنا واللي علينا."]);
            }
            case ReportKind.ExpiringBatches:
            {
                var list = await r.GetExpiringBatchesAsync(from, 90, ct);
                var rows = list.Select(x => new[] { x.ProductName, x.BatchNo, x.ExpiryDate is { } d ? Date(d) : "", Fmt.Qty(x.OnHand), x.IsExpired ? $"منتهي من {-x.DaysLeft} يوم" : $"فاضل {x.DaysLeft} يوم" }).ToList();
                return new("تشغيلات قربت تنتهي " + Date(from), ["الصنف", "رقم التشغيلة", "تاريخ الانتهاء", "الكمية", "الحالة"], rows, [list.Count == 0 ? "مفيش تشغيلات قربت تنتهي في الـ 90 يوم الجاية." : $"{list.Count} تشغيلة"]);
            }
            default:
            {
                var rep = await r.GetTopItemsWithHistoryAsync(from, to, 10, ct);
                return new("الأصناف الأكثر مبيعا", ["الصنف", "الكمية", "المبيعات"], rep.Rows.Select(x => new[] { x.ProductName, Fmt.Qty(x.QuantitySold), Fmt.Money(x.Revenue) }).ToList(), [],
                    [new("سجل تأثير المستندات والإلغاءات", rep.RevenueHistory.Select(AccountingHistoryDisplay.Row).ToList())],
                    HistoryWarnings(rep.UnknownEventAttributionRows, rep.RevenueHistory));
            }
        }
    }

    /// <summary>RPT-EXP: the same report as RunAsync, as typed cells (numbers stay numbers) in .xlsx or .csv bytes.</summary>
    public async Task<byte[]> ExportAsync(ReportKind kind, Guid? partyId, DateOnly from, DateOnly to, bool xlsx, CancellationToken ct = default)
    {
        if (kind is ReportKind.IncomeStatement or ReportKind.SalesProfit or ReportKind.TopItems)
        {
            var display = await RunAsync(kind, partyId, from, to, ct);
            using var exportScope = scopes.CreateScope();
            var reports = exportScope.ServiceProvider.GetRequiredService<ReportsService>();
            Alabed.Application.Services.ReportTable native = kind switch {
                ReportKind.IncomeStatement => ReportTableMappers.From(await reports.GetIncomeStatementAsync(from,to,ct)),
                ReportKind.SalesProfit => ReportTableMappers.From(await reports.GetSalesAndProfitAsync(from,to,ct)),
                _ => ReportTableMappers.From((await reports.GetTopItemsWithHistoryAsync(from,to,10,ct)).Rows)
            };
            var width = Math.Max(native.Columns.Count, 6);
            var columns = new List<ExportColumn> { new("القسم") };
            columns.AddRange(native.Columns);
            while(columns.Count < width+1) columns.Add(new ExportColumn("تفاصيل " + columns.Count));
            var rows = new List<IReadOnlyList<object?>>();
            foreach(var row in native.Rows) rows.Add(new object?[]{"ملخص"}.Concat(row).Concat(Enumerable.Repeat<object?>(null,width-row.Count)).ToArray());
            // Stage 7 (D19): the columns after "القسم" carry typed values (money, quantity, dates) and the export now
            // refuses text in them. The display lines (warnings, document histories) go in the text column alone, one
            // line each; the summary rows keep their real numbers so the sheet still adds up in Excel.
            foreach(var warning in display.Warnings ?? []) rows.Add(new object?[]{"تنبيه: " + warning}.Concat(Enumerable.Repeat<object?>(null,width)).ToArray());
            foreach(var section in display.Histories ?? []) {
                rows.Add(new object?[]{section.Title}.Concat(Enumerable.Repeat<object?>(null,width)).ToArray());
                foreach(var row in section.Rows) rows.Add(new object?[]{$"{section.Title} · {row.DateText} · {row.KindText} · {row.Number} · {row.Effect} · {row.AmountText} · {row.Accuracy}"}.Concat(Enumerable.Repeat<object?>(null,width)).ToArray());
            }
            var export = new Alabed.Application.Services.ReportTable(display.Title, columns, rows);
            return xlsx ? ReportExportService.ExportXlsx(export) : ReportExportService.ExportCsv(export);
        }
        using var s = scopes.CreateScope();
        var r = s.ServiceProvider.GetRequiredService<ReportsService>();
        Alabed.Application.Services.ReportTable table;
        switch (kind)
        {
            case ReportKind.PartyStatement: table = ReportTableMappers.From(await r.GetPartyStatementAsync(partyId!.Value, from, to, ct)); break;
            case ReportKind.DailyTreasury: table = ReportTableMappers.From(await r.GetDailyTreasurySummaryAsync(from, ct)); break;
            case ReportKind.SalesProfit: table = ReportTableMappers.From(await r.GetSalesAndProfitAsync(from, to, ct)); break;
            case ReportKind.StockValuation: table = ReportTableMappers.From(await r.GetStockValuationAsync(null, ct)); break;
            case ReportKind.LowStock: table = ReportTableMappers.From(await r.GetLowStockAsync(ct)); break;
            case ReportKind.PurchasesByItem or ReportKind.PurchasesBySupplier: table = ReportTableMappers.From(await r.GetPurchasesAsync(from, to, ct), kind == ReportKind.PurchasesBySupplier); break;
            case ReportKind.DebtAgingCustomers or ReportKind.DebtAgingSuppliers:
            {
                var customers = kind == ReportKind.DebtAgingCustomers;
                var rep = await r.GetDebtAgingAsync(from, ct);
                table = ReportTableMappers.From(rep with { Rows = rep.Rows.Where(x => x.IsCustomer == customers).ToList() });
                break;
            }
            case ReportKind.DueInstallments: table = ReportTableMappers.From(await r.GetDueInstallmentsAsync(from, ct)); break;
            case ReportKind.IncomeStatement: table = ReportTableMappers.From(await r.GetIncomeStatementAsync(from, to, ct)); break;
            case ReportKind.BalanceSheet: table = ReportTableMappers.From(await r.GetBalanceSheetAsync(from, ct)); break;
            case ReportKind.ExpiringBatches: table = ReportTableMappers.From(await r.GetExpiringBatchesAsync(from, 90, ct)); break;
            default: table = ReportTableMappers.From(await r.GetTopItemsAsync(from, to, 10, ct)); break;
        }
        return xlsx ? ReportExportService.ExportXlsx(table) : ReportExportService.ExportCsv(table);
    }
}
