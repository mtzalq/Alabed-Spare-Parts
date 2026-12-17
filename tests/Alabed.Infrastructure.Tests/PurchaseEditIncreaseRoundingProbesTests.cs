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
/// 12.1 evidence. The increase guard on a posted purchase compares AverageOf(lineTotal, baseQty) before and after.
/// Because the total scales linearly with the quantity for a fixed unit price, the rounded unit is the same on both
/// sides and no rounding-only refusal should be reachable. This probe tries hard to make one happen: prices whose
/// piastre value is fractional, quantities that flip the rounding, and it asserts the increase is accepted and the
/// stamped delta is the exact money. If a case ever refuses with the rounding message, this test fails and the
/// claim is wrong - that is the point.
/// </summary>
public class PurchaseEditIncreaseRoundingProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, PurchaseInvoiceEditService Edits,
        Guid Warehouse, Guid Supplier, Guid Product, Guid ProductUnit);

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
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var edits = new PurchaseInvoiceEditService(new PurchaseInvoiceRepository(c), cat, stock,
            new PartyPaymentRepository(c), set, uow, clock, new AllowAllGate(), new AuditLogRepository(c),
            new PurchaseReturnRepository(c), new InvoiceRevisionRepository(c));

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        return new Env(c, edits, wh, supplier, prod, pu);
    }

    private sealed class AllowAllGate : IPostedEditGate
    {
        public Task RunAsync(Func<Task> work, CancellationToken ct = default) => work();
    }

    [Theory]
    [InlineData(3, 4.333, 4)]
    [InlineData(3, 0.335, 6)]
    [InlineData(7, 3.3333, 11)]
    [InlineData(5, 1.005, 9)]
    [InlineData(11, 8.3333, 13)]
    [InlineData(9, 0.665, 17)]
    public async Task a_rounding_only_refusal_is_not_reachable_on_a_fixed_unit_price(decimal qty, decimal price, decimal newQty)
    {
        var e = await CreateAsync();
        var day = new DateOnly(2026, 12, 1);

        var purchase = new PurchaseInvoiceService(new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new SettingsRepository(e.Ctx),
            new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc)));
        var id = await purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            day, e.Supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, price)]));
        await purchase.PostAsync(id);

        var lineId = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines.Single().Id;
        var oldTotal = (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines.Single().LineTotal;

        var outcome = await e.Edits.EditPostedPurchaseInvoiceAsync(id, new EditPostedPurchaseInput(
            day, null, e.Supplier, null, null, null,
            [new EditPostedPurchaseLineInput(lineId, e.Product, e.ProductUnit, newQty, price)]),
            "زيادة الكمية", 0);

        outcome.Refusal.ShouldBeNull(
            $"زيادة من {qty} لـ{newQty} بسعر {price} اترفضت بسبب التقريب: {outcome.Refusal?.Message}");

        // The receipts of this line add up to the line's sealed total: the delta is the exact money, never a
        // rounded unit times the quantity.
        var receipts = (await e.Ctx.StockMovements.AsNoTracking()
                .Where(m => m.SourceDocType == DocumentKind.PurchaseInvoice && m.SourceDocId == id)
                .ToListAsync())
            .Where(m => m.BaseQuantity.Thousandths > 0 && m.CostAmount is not null).ToList();
        receipts.Count.ShouldBe(2);
        receipts.Sum(m => m.CostAmount!.Value.Piastres).ShouldBe(
            (await e.Ctx.PurchaseInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id)).Lines.Single().LineTotal.Piastres);
        oldTotal.Piastres.ShouldBeLessThan(receipts.Sum(m => m.CostAmount!.Value.Piastres));
    }
}
