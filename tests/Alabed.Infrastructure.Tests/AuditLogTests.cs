using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>GEN-10 audit: the atomic cancel writes one linked entry; post and payment-void write their own.</summary>
public class AuditLogTests
{
    [Fact]
    public async Task Atomic_cancel_writes_one_linked_audit_entry()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var _ = conn;
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c); ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c); var seq = new DocumentSequenceRepository(c);
        var stock = new StockRepository(c); var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c); var pays = new PartyPaymentRepository(c);
        IAuditLogRepository audit = new AuditLogRepository(c);
        var catalog = new CatalogService(cat, uow);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock, audit);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock, audit);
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

        await salesSvc.VoidInvoiceWithPaymentsAsync(inv, "إلغاء بالخطأ");

        var entries = await c.AuditLogs.OrderBy(a => a.At).ToListAsync();
        entries.ShouldContain(a => a.Action == "SalesInvoice.Post" && a.DocumentId == inv);
        var cancel = entries.Single(a => a.Action == "SalesInvoice.VoidWithPayments" && a.DocumentId == inv);
        cancel.Reason.ShouldBe("إلغاء بالخطأ");
        cancel.LinkedDocumentIds.ShouldNotBeNullOrEmpty();
        cancel.LinkedDocumentIds!.Split(',').Select(Guid.Parse).ShouldBe(
            new[] { p1, p2 }, ignoreOrder: true);
    }
}
