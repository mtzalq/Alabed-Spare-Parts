using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>LED-03 debt aging, PAY-05 credit offset, INV-08 stock count sessions.</summary>
public class BeyondBuild1Tests
{
    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PaymentService Payments, ReportsService Reports,
        StockCountService StockCounts, Guid Warehouse, Guid Unit, Guid Customer, Guid Supplier,
        Guid Product, Guid ProductUnit, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c); var stock = new StockRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
        var reports = new ReportsService(cat, sales, pur, pays,
            new ExpenseRepository(c), new ChequeRepository(c), stock,
            new PartyLedgerService(cat, sales, pur, pays));
        var stockCounts = new StockCountService(new StockCountRepository(c), stock, seq, uow, clock);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        return new Env(c, catalog, salesSvc, purSvc, paySvc, reports, stockCounts,
            wh, unit, customer, supplier, prod, pu, clock);
    }

    private static async Task<Guid> SellAsync(Env e, DateOnly date, decimal price, DateOnly? dueDate = null)
    {
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            date, e.Customer, null, e.Warehouse, dueDate, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, price)]));
        await e.Sales.PostAsync(id, new PostSalesOptions());
        return id;
    }

    private static async Task<Guid> BuyAsync(Env e, DateOnly date, decimal qty, decimal cost, DateOnly? dueDate = null)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            date, e.Supplier, null, e.Warehouse, dueDate, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
        return id;
    }

    // ---------- LED-03 ----------

    [Fact]
    public async Task Aging_buckets_open_invoices_by_age_basis_T_LED_03a_b()
    {
        var e = await CreateAsync();
        var seedPurchase = await BuyAsync(e, new DateOnly(2026, 9, 1), 10m, 5m); // stock for the sales
        var payMethod = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        await e.Payments.CreateAsync(new DateOnly(2026, 9, 2), e.Supplier, PaymentDirection.Disbursement, 50m, payMethod,
            [new AllocationInput(DocumentKind.PurchaseInvoice, seedPurchase, 50m)]); // settled, so it stays out of aging

        // 10 days old at asOf -> bucket 0-30; 45 days old -> bucket 31-60
        await SellAsync(e, new DateOnly(2026, 11, 17), 100m);
        await SellAsync(e, new DateOnly(2026, 10, 13), 200m);
        // dated 1 Oct, due 20 Oct: aged from the due date -> 38 days at asOf -> 31-60, basis shown
        await SellAsync(e, new DateOnly(2026, 10, 1), 300m, dueDate: new DateOnly(2026, 10, 20));
        // supplier side: unpaid purchase 100 days old -> +90
        await BuyAsync(e, new DateOnly(2026, 8, 19), 1m, 400m);

        var report = await e.Reports.GetDebtAgingAsync(new DateOnly(2026, 11, 27));

        report.Rows.Count.ShouldBe(4);
        var row100 = report.Rows.Single(r => r.Outstanding.ToPounds() == 100m);
        row100.Bucket.ShouldBe("0-30");
        row100.DaysPast.ShouldBe(10);
        row100.AgeFromDueDate.ShouldBeFalse();

        report.Rows.Single(r => r.Outstanding.ToPounds() == 200m).Bucket.ShouldBe("31-60");

        var dueRow = report.Rows.Single(r => r.Outstanding.ToPounds() == 300m);
        dueRow.AgeFromDueDate.ShouldBeTrue();
        dueRow.DaysPast.ShouldBe(38); // from 20 Oct, not from 1 Oct
        dueRow.Bucket.ShouldBe("31-60");

        report.CustomerTotals.Days0To30.ToPounds().ShouldBe(100m);
        report.CustomerTotals.Days31To60.ToPounds().ShouldBe(500m);
        report.SupplierTotals.Over90.ToPounds().ShouldBe(400m);
    }

    [Fact]
    public async Task Aging_drops_paid_invoices_and_nets_partial_allocations()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m);
        var paid = await SellAsync(e, new DateOnly(2026, 11, 1), 500m);
        var partial = await SellAsync(e, new DateOnly(2026, 11, 1), 1000m);

        var method = (await new CatalogRepository(e.Ctx).ListPaymentMethodsAsync());
        Guid methodId;
        if (method.Count == 0) methodId = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        else methodId = method[0].Id;

        // fully covers the 500 invoice; 400 against the 1000 invoice
        await e.Payments.CreateAsync(new DateOnly(2026, 11, 2), e.Customer, PaymentDirection.Receipt, 900m, methodId,
            [new AllocationInput(DocumentKind.SalesInvoice, paid, 500m),
             new AllocationInput(DocumentKind.SalesInvoice, partial, 400m)]);

        var report = await e.Reports.GetDebtAgingAsync(new DateOnly(2026, 11, 27));
        report.Rows.ShouldNotContain(r => r.InvoiceId == paid);
        report.Rows.Single(r => r.InvoiceId == partial).Outstanding.ToPounds().ShouldBe(600m);
    }

    // ---------- PAY-05 ----------

    [Fact]
    public async Task Credit_offset_applies_unallocated_credit_oldest_first_T_PAY_05a()
    {
        var e = await CreateAsync();
        var methodId = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m);

        // customer pays 300 with no allocation -> credit on account
        await e.Payments.CreateAsync(new DateOnly(2026, 11, 2), e.Customer, PaymentDirection.Receipt, 300m, methodId, []);
        (await e.Payments.GetUnallocatedCreditAsync(e.Customer, PaymentDirection.Receipt)).ToPounds().ShouldBe(300m);

        // new invoice 1000 -> offset leaves 700
        var invoiceId = await SellAsync(e, new DateOnly(2026, 11, 3), 1000m);
        var applied = await e.Payments.ApplyCreditAsync(e.Customer, DocumentKind.SalesInvoice, invoiceId);
        applied.ToPounds().ShouldBe(300m);

        var invoice = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(invoiceId);
        invoice!.PaidAmount.ToPounds().ShouldBe(300m);
        (invoice.Total - invoice.PaidAmount).ToPounds().ShouldBe(700m);
        (await e.Payments.GetUnallocatedCreditAsync(e.Customer, PaymentDirection.Receipt)).ToPounds().ShouldBe(0m);
    }

    [Fact]
    public async Task Credit_offset_never_exceeds_the_invoice_and_keeps_the_remainder()
    {
        var e = await CreateAsync();
        var methodId = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m);

        await e.Payments.CreateAsync(new DateOnly(2026, 11, 2), e.Customer, PaymentDirection.Receipt, 1500m, methodId, []);
        var invoiceId = await SellAsync(e, new DateOnly(2026, 11, 3), 1000m);

        var applied = await e.Payments.ApplyCreditAsync(e.Customer, DocumentKind.SalesInvoice, invoiceId);
        applied.ToPounds().ShouldBe(1000m);
        (await e.Payments.GetUnallocatedCreditAsync(e.Customer, PaymentDirection.Receipt)).ToPounds().ShouldBe(500m);
    }

    // ---------- INV-08 ----------

    [Fact]
    public async Task Stock_count_approval_adjusts_the_difference_and_locks_the_session_T_INV_08a()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m); // book 10

        var sessionId = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(sessionId, e.Product, 8m); // actual 8
        await e.StockCounts.ApproveAsync(sessionId);

        var movements = await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse);
        var adjustment = movements.Single(m => m.MovementType == StockMovementType.StockAdjustment);
        adjustment.BaseQuantity.Thousandths.ShouldBe(-2000); // -2
        adjustment.SourceDocType.ShouldBe(DocumentKind.StocktakingSession);
        adjustment.SourceDocId.ShouldBe(sessionId);

        var onHand = StockLedger.Replay(movements.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt)).QuantityOnHand;
        onHand.Thousandths.ShouldBe(8000);

        // approved session is locked
        await Should.ThrowAsync<DomainException>(() => e.StockCounts.SetCountAsync(sessionId, e.Product, 5m));
        await Should.ThrowAsync<DomainException>(() => e.StockCounts.ApproveAsync(sessionId));

        // book quantity kept on the line for the count-difference report (RPT-07)
        var session = await new StockCountRepository(e.Ctx).GetWithLinesAsync(sessionId);
        session!.Lines.Single().BookQuantity!.Value.Thousandths.ShouldBe(10000);
    }

    [Fact]
    public async Task Stock_count_surplus_is_costed_at_the_pool_average_not_left_unknown_T_INV_11b()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m); // book 10

        var sessionId = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(sessionId, e.Product, 12m); // actual 12
        await e.StockCounts.ApproveAsync(sessionId);

        var movements = await new StockRepository(e.Ctx).GetMovementsAsync(e.Product, e.Warehouse);
        var adjustment = movements.Single(m => m.MovementType == StockMovementType.StockAdjustment);
        adjustment.BaseQuantity.Thousandths.ShouldBe(2000);
        // Premise change (review item A, approved): a surplus is costed at approval (pool average 5.00), never stored as unknown.
        adjustment.CostUnknown.ShouldBeFalse();
        adjustment.CostAmount!.Value.Piastres.ShouldBe(1000);
    }

    [Fact]
    public async Task Uncounted_products_are_untouched_unless_explicitly_zeroed()
    {
        var e = await CreateAsync();
        await BuyAsync(e, new DateOnly(2026, 11, 1), 10m, 5m);
        var otherUnit = e.ProductUnit;
        var prod2 = await e.Catalog.CreateProductAsync("P2", "طرمبة", e.Unit);
        var pu2 = (await new CatalogRepository(e.Ctx).GetProductWithUnitsAsync(prod2))!.Units.First().Id;
        var buyId = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 1), e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(prod2, pu2, 4m, 7m)]));
        await e.Purchase.PostAsync(buyId);

        // default: only the counted product adjusts
        var s1 = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(s1, e.Product, 10m); // matches book -> no movement
        await e.StockCounts.ApproveAsync(s1);
        var m2 = await new StockRepository(e.Ctx).GetMovementsAsync(prod2, e.Warehouse);
        m2.ShouldNotContain(m => m.MovementType == StockMovementType.StockAdjustment);

        // explicit: uncounted products are treated as zero
        var s2 = await e.StockCounts.CreateSessionAsync(new DateOnly(2026, 11, 27), e.Warehouse);
        await e.StockCounts.SetCountAsync(s2, e.Product, 10m);
        await e.StockCounts.ApproveAsync(s2, adjustUncounted: true);
        m2 = await new StockRepository(e.Ctx).GetMovementsAsync(prod2, e.Warehouse);
        m2.Single(m => m.MovementType == StockMovementType.StockAdjustment)
            .BaseQuantity.Thousandths.ShouldBe(-4000);
        _ = otherUnit;
    }
}
