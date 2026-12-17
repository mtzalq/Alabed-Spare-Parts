using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// G63 / T-SAL-41a: voiding a 1000 invoice with payments 600 + 400 cancels all in one transaction.
public class AtomicCancelTests
{
    [Fact]
    public async Task T_SAL_41a_cancel_invoice_with_two_payments_is_atomic()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:"); conn.Open();
        await using var _ = conn;
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        c.Database.EnsureCreated();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
        var stock = new StockRepository(c); var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c); var pays = new PartyPaymentRepository(c);
        var catalog = new CatalogService(cat, uow);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
        var unit = await catalog.CreateUnitAsync("قطعة");
        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var cust = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var method = await catalog.CreatePaymentMethodAsync("نقدي");
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        await TestStock.SeedAsync(c, prod);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

        var inv = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), cust, null, wh, null, null,
            [new InvoiceLineInput(prod, pu, 1m, 1000m)]));
        await salesSvc.PostAsync(inv, new PostSalesOptions());
        var p1 = await paySvc.CreateAsync(new DateOnly(2026, 11, 27), cust, PaymentDirection.Receipt, 600m, method,
            [new AllocationInput(DocumentKind.SalesInvoice, inv, 600m)]);
        var p2 = await paySvc.CreateAsync(new DateOnly(2026, 11, 27), cust, PaymentDirection.Receipt, 400m, method,
            [new AllocationInput(DocumentKind.SalesInvoice, inv, 400m)]);

        // Owner decision (GEN-10): the atomic path is the dedicated API; plain VoidAsync stays the guard.
        await salesSvc.VoidInvoiceWithPaymentsAsync(inv, "إلغاء بالخطأ");

        c.ChangeTracker.Clear();
        (await sales.GetWithLinesAsync(inv))!.Status.ShouldBe(DocumentStatus.Voided);
        (await pays.GetWithAllocationsAsync(p1))!.Status.ShouldBe(DocumentStatus.Voided);
        (await pays.GetWithAllocationsAsync(p2))!.Status.ShouldBe(DocumentStatus.Voided);
        // TODO once API exists: customer balance back to pre-invoice, audit entries linked, rollback when any part fails.
    }
}
