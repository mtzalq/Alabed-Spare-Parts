using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// E3 for purchases: the "معدّلة" mark must read the purchase edit action for a purchase invoice, and must not
/// pick up the sales action for the same document id. Until now only the sales side had a mark, so a purchase
/// print or list could not say a posted purchase had been edited.
/// </summary>
public class PurchaseEditMarkProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, PurchaseInvoiceEditService Edits, IAuditLogRepository Audit,
        Guid Warehouse, Guid Supplier, Guid Product, Guid ProductUnit, FixedClock Clock);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var stock = new StockRepository(c);
        var audit = new AuditLogRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var edits = new PurchaseInvoiceEditService(new PurchaseInvoiceRepository(c), cat, stock,
            new PartyPaymentRepository(c), set, uow, clock, new AllowAllGate(), audit,
            new PurchaseReturnRepository(c), new InvoiceRevisionRepository(c));

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        return new Env(c, edits, audit, wh, supplier, prod, pu, clock);
    }

    private sealed class AllowAllGate : IPostedEditGate
    {
        public Task RunAsync(Func<Task> work, CancellationToken ct = default) => work();
    }

    [Fact]
    public async Task a_purchase_edit_marks_the_purchase_and_never_the_sale()
    {
        var e = await CreateAsync();
        var invoiceId = Guid.NewGuid();

        (await e.Edits.GetEditMarkAsync(invoiceId)).ShouldBeNull();   // never edited

        var at = new DateTime(2026, 12, 10, 11, 30, 0, DateTimeKind.Utc);
        await e.Audit.AddAsync(new AuditLog(at, PurchaseInvoiceEditService.AuditAction,
            documentKind: DocumentKind.PurchaseInvoice, documentId: invoiceId));
        await e.Ctx.SaveChangesAsync();

        var mark = await e.Edits.GetEditMarkAsync(invoiceId);
        mark.ShouldNotBeNull();
        mark!.LastEditedAtUtc.ShouldBe(at);

        // A sales mark for the same id must stay empty: the kinds are separate ledgers of actions.
        var sales = new SalesInvoiceEditService(new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), e.Clock, new AllowAllGate(),
            new AuditLogRepository(e.Ctx), new SalesReturnRepository(e.Ctx), new InstallmentRepository(e.Ctx),
            new InvoiceRevisionRepository(e.Ctx));
        (await sales.GetEditMarkAsync(invoiceId)).ShouldBeNull();
    }
}
