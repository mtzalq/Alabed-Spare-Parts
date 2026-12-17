using Alabed.Application.Services;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Stage 7 of the inspection report: the export the accountant actually opens (D19, D16).
/// Every probe checks the bytes the owner gets, not the model behind them.
/// </summary>
public class Stage7ExportProbesTests
{
    private static PurchasesReport Sample() => new(
        Money.FromPounds(300m),
        [new PurchasesByItemRow(Guid.NewGuid(), "بلية", Quantity.FromUnits(10m), Money.FromPounds(100m))],
        [
            new PurchasesBySupplierRow(Guid.NewGuid(), "مورد أ", 2, Money.FromPounds(200m)),
            new PurchasesBySupplierRow(Guid.NewGuid(), "مورد ب", 1, Money.FromPounds(100m)),
        ]);

    // ---------------- D16: "المشتريات حسب المورد" is a supplier table, not the items table ----------------
    [Fact]
    public void D16_purchases_by_supplier_exports_one_row_per_supplier()
    {
        var table = ReportTableMappers.From(Sample(), bySupplier: true);

        table.Title.ShouldBe("المشتريات حسب المورد");
        table.Columns.Select(c => c.Header).ShouldBe(["المورد", "عدد الفواتير", "الإجمالي"]);
        table.Rows.Count.ShouldBe(2);
        table.Rows[0][0].ShouldBe("مورد أ");
        ((Money)table.Rows[0][2]!).Piastres.ShouldBe(20000);
        // The item table must not be smuggled in under the supplier title.
        table.Rows.ShouldNotContain(r => (r[0] as string) == "بلية");

        var csv = System.Text.Encoding.UTF8.GetString(ReportExportService.ExportCsv(table));
        csv.ShouldContain("مورد أ");
        csv.ShouldContain("200.00");
        csv.ShouldNotContain("بلية");
    }

    [Fact]
    public void D16_the_items_table_is_still_the_items_table()
    {
        var table = ReportTableMappers.From(Sample());
        table.Title.ShouldBe("المشتريات حسب الصنف");
        table.Columns.Select(c => c.Header).ShouldBe(["الصنف", "الكمية", "المبلغ"]);
        table.Rows[0][0].ShouldBe("بلية");
    }

    // ---------------- D19: a number column never carries text ----------------
    [Fact]
    public void D19_a_text_value_in_a_money_column_is_refused_by_both_writers()
    {
        var broken = new ReportTable("تقرير",
            [new ExportColumn("المبلغ", ExportColumnKind.Money)],
            [new List<object?> { "١٢٣.٤٥" }]);

        Should.Throw<InvalidOperationException>(() => ReportExportService.ExportCsv(broken));
        Should.Throw<InvalidOperationException>(() => ReportExportService.ExportXlsx(broken));
    }

    [Fact]
    public void D19_the_aging_sheet_carries_numbers_and_arabic_labels()
    {
        var report = new DebtAgingReport(
            [
                new DebtAgingRow(Guid.NewGuid(), "عميل", true, DocumentKind.SalesInvoice, Guid.NewGuid(), "12",
                    new DateOnly(2026, 1, 1), null, false, 120, "+90", Money.FromPounds(60m)),
            ],
            new DebtAgingBuckets(Money.Zero, Money.Zero, Money.Zero, Money.FromPounds(60m)),
            new DebtAgingBuckets(Money.Zero, Money.Zero, Money.Zero, Money.Zero));

        var table = ReportTableMappers.From(report);
        table.Columns.Single(c => c.Header == "المستحق").Kind.ShouldBe(ExportColumnKind.Money);
        table.Rows[0][1].ShouldBe("فاتورة بيع");          // was "SalesInvoice"
        table.Rows[0][5].ShouldBe("أكثر من 90 يوم");       // was "+90"

        var csv = System.Text.Encoding.UTF8.GetString(ReportExportService.ExportCsv(table));
        csv.ShouldContain("60.00");
        csv.ShouldNotContain("SalesInvoice");
        csv.ShouldNotContain("+90");
    }
}
