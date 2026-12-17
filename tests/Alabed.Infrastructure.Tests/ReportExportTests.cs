using System.Text;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// RPT-EXP round-trip: a real report -> ReportTable -> .xlsx / .csv -> read the files back and
/// prove the sheet is RTL, the Arabic headers landed, numbers are numeric cells (not text), and
/// the csv carries a UTF-8 BOM with invariant numbers.
/// </summary>
public class ReportExportTests
{
    private static async Task<(ReportsService Reports, DateOnly Today)> BuildRigWithOneSaleAsync()
    {
        var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));

        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var stock = new StockRepository(c);
        var srets = new SalesReturnRepository(c);

        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock, salesReturns: srets);

        var unit = await catalog.CreateUnitAsync("قطعة");
        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var cash = await catalog.CreatePaymentMethodAsync("نقدي");
        var customer = await catalog.CreatePartyAsync("C1", "عادل", PartyType.Customer);
        var product = await catalog.CreateProductAsync("P-A", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(product))!.Units.First().Id;

        await stock.AddMovementAsync(new Alabed.Domain.Entities.Stock.StockMovement(
            product, wh, null, Quantity.FromUnits(100m), Money.FromPiastres(150),
            StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, product,
            clock.UtcNow, clock.UtcNow));

        var id = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
            clock.Today, customer, null, wh, null, null,
            [new InvoiceLineInput(product, pu, 2m, 10.00m)]));
        await salesSvc.PostAsync(id, new PostSalesOptions());

        var reports = new ReportsService(cat, sales, pur, pays, new ExpenseRepository(c),
            new ChequeRepository(c), stock,
            new PartyLedgerService(cat, sales, pur, pays, salesReturns: srets,
                purchaseReturns: new PurchaseReturnRepository(c)),
            new IncomeVoucherRepository(c), new TreasuryTransferRepository(c), salesReturns: srets);
        return (reports, clock.Today);
    }

    [Fact]
    public async Task Xlsx_round_trip_rtl_sheet_arabic_headers_numbers_as_numbers()
    {
        var (reports, today) = await BuildRigWithOneSaleAsync();
        var report = await reports.GetSalesAndProfitAsync(today, today);
        var table = ReportTableMappers.From(report);

        var bytes = ReportExportService.ExportXlsx(table);
        bytes.Length.ShouldBeGreaterThan(1000);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.Single();
        sheet.RightToLeft.ShouldBeTrue();

        sheet.Cell(1, 1).GetString().ShouldBe("الصنف");
        sheet.Cell(1, 3).GetString().ShouldBe("الإيراد");
        sheet.Cell(2, 1).GetString().ShouldBe("بلية");
        sheet.Cell(2, 2).DataType.ShouldBe(XLDataType.Number); // quantity
        sheet.Cell(2, 2).GetDouble().ShouldBe(2.0);
        sheet.Cell(2, 3).DataType.ShouldBe(XLDataType.Number); // money as a number, never text
        sheet.Cell(2, 3).GetDouble().ShouldBe(20.0);
        sheet.Cell(2, 5).GetDouble().ShouldBe(17.0); // profit after the 3.00 cost
        sheet.LastRowUsed()!.RowNumber().ShouldBe(2);
    }

    [Fact]
    public async Task Csv_round_trip_utf8_bom_arabic_headers_invariant_numbers()
    {
        var (reports, today) = await BuildRigWithOneSaleAsync();
        var table = ReportTableMappers.From(await reports.GetSalesAndProfitAsync(today, today));

        var bytes = ReportExportService.ExportCsv(table);
        bytes.Take(3).ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF }); // UTF-8 BOM

        var text = Encoding.UTF8.GetString(bytes.Skip(3).ToArray());
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(2);
        lines[0].ShouldContain("الصنف");
        lines[0].ShouldContain("الإيراد");
        lines[1].ShouldContain("بلية");
        lines[1].ShouldContain(",20.00,"); // invariant: dot decimal, no thousands separator
        lines[1].ShouldContain(",17.00");
    }

    [Fact]
    public void Empty_report_exports_headers_only_without_throwing()
    {
        var empty = new ReportTable("تقرير فارغ",
            [new ExportColumn("العمود"), new ExportColumn("المبلغ", ExportColumnKind.Money)],
            []);

        using var workbook = new XLWorkbook(new MemoryStream(ReportExportService.ExportXlsx(empty)));
        var sheet = workbook.Worksheets.Single();
        sheet.RightToLeft.ShouldBeTrue();
        sheet.Cell(1, 1).GetString().ShouldBe("العمود");
        sheet.LastRowUsed()!.RowNumber().ShouldBe(1);

        var csv = Encoding.UTF8.GetString(ReportExportService.ExportCsv(empty).Skip(3).ToArray());
        csv.Trim().ShouldBe("العمود,المبلغ");
    }

    [Fact]
    public async Task Income_statement_and_balance_sheet_export_as_labeled_money_rows()
    {
        var (reports, today) = await BuildRigWithOneSaleAsync();
        var incomeStatement = ReportTableMappers.From(
            await reports.GetIncomeStatementAsync(today, today));
        incomeStatement.Rows.Count.ShouldBe(8);
        incomeStatement.Rows[0][0].ShouldBe("الإيرادات");
        incomeStatement.Rows[0][1].ShouldBeOfType<Money>();

        var csv = Encoding.UTF8.GetString(
            ReportExportService.ExportCsv(incomeStatement).Skip(3).ToArray());
        csv.ShouldContain("الإيرادات,20.00");
        csv.ShouldContain("صافي الربح,17.00");

        var balanceSheet = ReportTableMappers.From(await reports.GetBalanceSheetAsync(today));
        balanceSheet.Rows.Count.ShouldBe(8);
        var xlsx = ReportExportService.ExportXlsx(balanceSheet);
        using var workbook = new XLWorkbook(new MemoryStream(xlsx));
        workbook.Worksheets.Single().RightToLeft.ShouldBeTrue();
    }
}
