using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>Column kind decides how a value lands in the file: numbers as numbers, dates as dates.</summary>
public enum ExportColumnKind { Text, Money, Quantity, Integer, Date, DateTime }

public sealed record ExportColumn(string Header, ExportColumnKind Kind = ExportColumnKind.Text);

/// <summary>A report flattened to a named table: Arabic headers plus typed rows.</summary>
public sealed record ReportTable(
    string Title, IReadOnlyList<ExportColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);

/// <summary>
/// RPT-EXP: exports any report (as a ReportTable, see ReportTableMappers) to .xlsx or .csv.
/// xlsx: RTL worksheet, Arabic headers, numbers written as numbers (never text). csv: UTF-8
/// with BOM so Excel on Windows reads the Arabic correctly; invariant number formatting.
/// Built on ClosedXML (MIT license).
/// </summary>
public static class ReportExportService
{
    public static byte[] ExportXlsx(ReportTable table)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SheetName(table.Title));
        sheet.RightToLeft = true;

        for (var c = 0; c < table.Columns.Count; c++)
        {
            var cell = sheet.Cell(1, c + 1);
            cell.Value = table.Columns[c].Header;
            cell.Style.Font.Bold = true;
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var cell = sheet.Cell(r + 2, c + 1);
                WriteCell(cell, table.Columns[c].Kind, c < row.Count ? row[c] : null);
            }
        }

        sheet.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] ExportCsv(ReportTable table)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', table.Columns.Select(c => Escape(c.Header))));
        foreach (var row in table.Rows)
            sb.AppendLine(string.Join(',', table.Columns.Select((col, i) =>
                Escape(Format(col.Kind, i < row.Count ? row[i] : null)))));
        // UTF-8 BOM: Excel's Arabic text detection depends on it.
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    private static void WriteCell(IXLCell cell, ExportColumnKind kind, object? value)
    {
        switch (kind, value)
        {
            case (_, null):
                cell.Value = Blank.Value;
                break;
            case (ExportColumnKind.Money, Money m):
                cell.Value = m.ToPounds();
                cell.Style.NumberFormat.Format = "#,##0.00";
                break;
            case (ExportColumnKind.Quantity, Quantity q):
                cell.Value = q.ToUnits();
                cell.Style.NumberFormat.Format = "#,##0.###";
                break;
            case (ExportColumnKind.Integer, int i):
                cell.Value = i;
                break;
            case (ExportColumnKind.Integer, long l):
                cell.Value = l;
                break;
            case (ExportColumnKind.Date, DateOnly d):
                cell.Value = d.ToDateTime(TimeOnly.MinValue);
                cell.Style.DateFormat.Format = "yyyy-MM-dd";
                break;
            case (ExportColumnKind.DateTime, DateTime dt):
                // Text, not a date cell: Excel cannot render the Arabic ص/م marker
                // with Latin digits deterministically, and the owner rule is fixed.
                cell.Value = FormatDateTime(dt);
                break;
            case (ExportColumnKind.Money or ExportColumnKind.Quantity or ExportColumnKind.Integer
                or ExportColumnKind.Date or ExportColumnKind.DateTime, _):
                throw new InvalidOperationException(
                    $"Column kind {kind} received a {value.GetType().Name} value.");
            default:
                cell.Value = value.ToString();
                break;
        }
    }

    private static string Format(ExportColumnKind kind, object? value)
    {
        // Stage 7 (D19): a number column that receives text must fail loudly in the CSV path too, instead of
        // exporting the text and leaving Excel with a column it cannot add up.
        var numericColumn = kind is ExportColumnKind.Money or ExportColumnKind.Quantity
            or ExportColumnKind.Integer or ExportColumnKind.Date or ExportColumnKind.DateTime;
        if (numericColumn && value is not null && value is not Money && value is not Quantity
            && value is not int && value is not long && value is not DateOnly && value is not DateTime)
            throw new InvalidOperationException($"Column kind {kind} received a {value.GetType().Name} value.");

        return (kind, value) switch
        {
            (_, null) => "",
            (ExportColumnKind.Money, Money m) => m.ToPounds().ToString("0.00", CultureInfo.InvariantCulture),
            (ExportColumnKind.Quantity, Quantity q) => q.ToUnits().ToString("0.###", CultureInfo.InvariantCulture),
            (ExportColumnKind.Date, DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            (ExportColumnKind.DateTime, DateTime dt) => FormatDateTime(dt),
            _ => value.ToString() ?? "",
        };
    }

    /// <summary>"2026-11-29 2:30 م": 12-hour clock, Latin digits, ص/م marker.</summary>
    public static string FormatDateTime(DateTime dt) =>
        dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " "
        + (dt.Hour % 12 == 0 ? 12 : dt.Hour % 12).ToString(CultureInfo.InvariantCulture) + ":"
        + dt.Minute.ToString("00", CultureInfo.InvariantCulture) + " " + (dt.Hour < 12 ? "ص" : "م");

    private static string Escape(string field) =>
        field.Contains(',') || field.Contains('"') || field.Contains('\n')
            ? $"\"{field.Replace("\"", "\"\"")}\""
            : field;

    private static string SheetName(string title)
    {
        // Excel sheet-name rules: max 31 chars, none of : \ / ? * [ ].
        var clean = new string(title.Where(ch => !":\\/?*[]".Contains(ch)).ToArray());
        return clean.Length > 31 ? clean[..31] : clean;
    }
}

/// <summary>Flattens each report DTO to a ReportTable with its Arabic headers (RPT-EXP).</summary>
public static class ReportTableMappers
{
    public static ReportTable From(SalesProfitReport report) => new(
        "المبيعات والأرباح",
        [Col("الصنف"), Col("الكمية", ExportColumnKind.Quantity), Col("الإيراد", ExportColumnKind.Money),
         Col("التكلفة", ExportColumnKind.Money), Col("الربح", ExportColumnKind.Money)],
        report.ByItem.Select(i => Row(i.ProductName, i.QuantitySold, i.Revenue, i.Cost, i.Profit))
            .Cast<IReadOnlyList<object?>>().ToList());

    /// <summary>
    /// Stage 7 (D16): "المشتريات حسب المورد" used to export the items table under the supplier title, so the
    /// report the owner asked for did not exist. Now the same report answers both questions.
    /// </summary>
    public static ReportTable From(PurchasesReport report, bool bySupplier = false) => bySupplier
        ? new ReportTable(
            "المشتريات حسب المورد",
            [Col("المورد"), Col("عدد الفواتير", ExportColumnKind.Integer), Col("الإجمالي", ExportColumnKind.Money)],
            report.BySupplier.Select(r => Row(r.SupplierName, r.InvoiceCount, r.Amount))
                .Cast<IReadOnlyList<object?>>().ToList())
        : new ReportTable(
            "المشتريات حسب الصنف",
            [Col("الصنف"), Col("الكمية", ExportColumnKind.Quantity), Col("المبلغ", ExportColumnKind.Money)],
            report.ByItem.Select(i => Row(i.ProductName, i.Quantity, i.Amount))
                .Cast<IReadOnlyList<object?>>().ToList());

    /// <summary>Stage 6 (D9): the exported sheet is for an Arabic accountant, not for the code.</summary>
    private static string KindLabel(DocumentKind kind) => kind switch
    {
        DocumentKind.SalesInvoice => "فاتورة بيع",
        DocumentKind.PurchaseInvoice => "فاتورة شراء",
        DocumentKind.SalesReturn => "مرتجع بيع",
        DocumentKind.PurchaseReturn => "مرتجع شراء",
        _ => kind.ToString(),
    };

    /// <summary>Stage 6 (D9): the aging buckets are internal keys ("+90"); the sheet says it in Arabic.</summary>
    private static string BucketLabel(string bucket) => bucket == "+90" ? "أكثر من 90 يوم" : bucket + " يوم";

    public static ReportTable From(DebtAgingReport report) => new(
        "أعمار المديونيات",
        [Col("الطرف"), Col("نوع الفاتورة"), Col("رقم الفاتورة"), Col("التاريخ", ExportColumnKind.Date),
         Col("أيام التأخير", ExportColumnKind.Integer), Col("الفئة"), Col("المستحق", ExportColumnKind.Money)],
        report.Rows.Select(r => Row(r.PartyName, KindLabel(r.InvoiceKind), r.Number ?? "",
                r.InvoiceDate, r.DaysPast, BucketLabel(r.Bucket), r.Outstanding))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IReadOnlyList<StockValuationRow> rows) => new(
        "تقييم المخزون",
        [Col("الكود"), Col("الصنف"), Col("المخزن"), Col("الرصيد", ExportColumnKind.Quantity),
         Col("متوسط التكلفة", ExportColumnKind.Money), Col("القيمة", ExportColumnKind.Money)],
        rows.Select(r => Row(r.Code, r.ProductName, r.WarehouseName, r.OnHand, r.AverageCost, r.StockValue))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IReadOnlyList<ItemMovementRow> rows) => new(
        "حركة صنف",
        [Col("التاريخ", ExportColumnKind.DateTime), Col("النوع"), Col("المخزن"),
         Col("الكمية", ExportColumnKind.Quantity), Col("الرصيد بعدها", ExportColumnKind.Quantity)],
        rows.Select(r => Row(r.Date, r.MovementType.ToString(), r.WarehouseName, r.BaseQuantity, r.RunningOnHand))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IReadOnlyList<DailyTreasuryRow> rows) => new(
        "الخزينة اليومية",
        [Col("الطريقة"), Col("مقبوضات", ExportColumnKind.Money), Col("مدفوعات", ExportColumnKind.Money),
         Col("مصروفات", ExportColumnKind.Money), Col("إيرادات", ExportColumnKind.Money),
         Col("تحويل وارد", ExportColumnKind.Money), Col("تحويل صادر", ExportColumnKind.Money),
         Col("الصافي", ExportColumnKind.Money)],
        rows.Select(r => Row(r.MethodName, r.ReceiptsIn, r.PaymentsOut, r.ExpensesOut, r.IncomeIn,
                r.TransferIn, r.TransferOut, r.Net))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IncomeStatement report) => new(
        "قائمة الدخل",
        [Col("البند"), Col("المبلغ", ExportColumnKind.Money)],
        new List<IReadOnlyList<object?>>
        {
            Row("الإيرادات", report.Revenue), Row("مرتجعات المبيعات", report.SalesReturns),
            Row("صافي الإيراد", report.NetRevenue), Row("تكلفة البضاعة المباعة", report.CostOfGoodsSold),
            Row("مجمل الربح", report.GrossProfit), Row("المصروفات", report.Expenses),
            Row("إيرادات أخرى", report.OtherIncome), Row("صافي الربح", report.NetProfit),
        });

    public static ReportTable From(BalanceSheet report) => new(
        "الميزانية",
        [Col("البند"), Col("المبلغ", ExportColumnKind.Money)],
        new List<IReadOnlyList<object?>>
        {
            Row("النقدية والبنوك", report.CashAndBanks), Row("المخزون", report.Inventory),
            Row("مديونية العملاء", report.CustomerReceivables),
            Row("شيكات تحت التحصيل", report.ChequesUnderCollection),
            Row("إجمالي الأصول", report.TotalAssets), Row("مستحقات الموردين", report.SupplierPayables),
            Row("إجمالي الالتزامات", report.TotalLiabilities), Row("حقوق الملكية", report.Equity),
        });

    public static ReportTable From(IReadOnlyList<ExpiringBatchRow> rows) => new(
        "الصلاحيات",
        [Col("الصنف"), Col("التشغيلة"), Col("تاريخ الصلاحية", ExportColumnKind.Date),
         Col("الرصيد", ExportColumnKind.Quantity), Col("الأيام المتبقية", ExportColumnKind.Integer)],
        rows.Select(r => Row(r.ProductName, r.BatchNo, r.ExpiryDate, r.OnHand, r.DaysLeft))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IReadOnlyList<DueInstallmentRow> rows) => new(
        "الأقساط المستحقة",
        [Col("العميل"), Col("رقم الفاتورة"), Col("القسط", ExportColumnKind.Integer),
         Col("الاستحقاق", ExportColumnKind.Date), Col("المبلغ", ExportColumnKind.Money),
         Col("المتبقي", ExportColumnKind.Money), Col("أيام التأخير", ExportColumnKind.Integer)],
        rows.Select(r => Row(r.CustomerName, r.InvoiceNumber ?? "", r.InstallmentNo, r.DueDate,
                r.Amount, r.Outstanding, r.DaysOverdue))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IReadOnlyList<LowStockRow> rows) => new(
        "نواقص الأصناف",
        [Col("الكود"), Col("الصنف"), Col("الرصيد", ExportColumnKind.Quantity),
         Col("الحد الأدنى", ExportColumnKind.Quantity)],
        rows.Select(r => Row(r.Code, r.ProductName, r.OnHand, r.MinStock))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(IReadOnlyList<TopItemRow> rows) => new(
        "الأصناف الأعلى مبيعا",
        [Col("الصنف"), Col("الكمية", ExportColumnKind.Quantity), Col("الإيراد", ExportColumnKind.Money)],
        rows.Select(r => Row(r.ProductName, r.QuantitySold, r.Revenue))
            .Cast<IReadOnlyList<object?>>().ToList());

    public static ReportTable From(PartyStatementReport report) => new(
        "كشف حساب",
        [Col("التاريخ", ExportColumnKind.Date), Col("البيان"), Col("رقم المستند"),
         Col("مدين", ExportColumnKind.Money), Col("دائن", ExportColumnKind.Money),
         Col("الرصيد", ExportColumnKind.Money)],
        report.Statement.Entries.Select(e => Row(e.Date, e.Description, e.DocumentNumber ?? "",
                e.Debit, e.Credit, e.RunningBalance))
            .Cast<IReadOnlyList<object?>>().ToList());

    private static ExportColumn Col(string header, ExportColumnKind kind = ExportColumnKind.Text) => new(header, kind);
    private static IReadOnlyList<object?> Row(params object?[] values) => values;
}
