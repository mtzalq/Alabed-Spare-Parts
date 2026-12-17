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
/// A2 drafts lifecycle (DEF-112): save / list / reopen / update same draft / delete,
/// for sales and purchases, with refusals for posted documents (GEN-02).
/// </summary>
public class DraftsLifecycleTests
{
    public sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchase = null!;
        public SettingsService Settings = null!;
        public FixedClock Clock = null!;
        public Guid Product, ProductUnit, Warehouse, Customer, Supplier;

        public static async Task<Env> CreateAsync()
        {
            var e = new Env(); e.Conn.Open();
            e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            e.Ctx.Database.EnsureCreated();
            var clock = new FixedClock(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc));
            e.Clock = clock;
            var c = e.Ctx; ICatalogRepository cat = new CatalogRepository(c);
            ISettingsRepository set = new SettingsRepository(c); IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c); var stock = new StockRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pay = new PartyPaymentRepository(c);
            e.Catalog = new CatalogService(cat, uow); e.Settings = new SettingsService(set, uow);
            e.Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pay, set, uow, clock);
            e.Purchase = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
            var unit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل نقدي", PartyType.Customer);
            e.Supplier = await e.Catalog.CreatePartyAsync("S1", "مورد رئيسي", PartyType.Supplier);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية 30205", unit);
            await TestStock.SeedAsync(c, e.Product);
            await e.Settings.SetTrackInventoryAsync(false);
            e.ProductUnit = (await cat.GetProductWithUnitsAsync(e.Product))!.Units.First().Id;
            return e;
        }

        public CreateSalesInvoiceInput SalesInput(decimal qty, decimal price, string? notes = null) => new(
            new DateOnly(2026, 11, 29), Customer, null, Warehouse, null, notes,
            [new InvoiceLineInput(Product, ProductUnit, qty, price)]);

        public CreatePurchaseInvoiceInput PurchaseInput(decimal qty, decimal price, string? notes = null) => new(
            new DateOnly(2026, 11, 29), Supplier, "SUP-9", Warehouse, null, notes,
            [new InvoiceLineInput(Product, ProductUnit, qty, price)]);

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Sales_update_draft_replaces_header_and_lines_and_recomputes_total()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 100m, "original"));

        var edited = e.SalesInput(2m, 40m, "edited") with { DueDate = new DateOnly(2026, 12, 15) };
        await e.Sales.UpdateDraftAsync(id, edited);

        e.Ctx.ChangeTracker.Clear();
        var inv = await e.Sales.GetDraftAsync(id);
        inv.Notes.ShouldBe("edited");
        inv.DueDate.ShouldBe(new DateOnly(2026, 12, 15));
        inv.Lines.Count.ShouldBe(1);
        inv.Lines.Single().Quantity.ToUnits().ShouldBe(2m);
        inv.Total.Piastres.ShouldBe(8000); // 2 x 40 pounds
    }

    [Fact]
    public async Task Sales_update_draft_refuses_posted_invoice()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 100m));
        await e.Sales.PostAsync(id, new PostSalesOptions());

        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.UpdateDraftAsync(id, e.SalesInput(2m, 50m)));
        ex.Message.ShouldContain("التعديل على المسودات فقط");
    }

    [Fact]
    public async Task Sales_update_draft_with_invalid_line_saves_nothing()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 100m, "original"));

        await Should.ThrowAsync<DomainException>(() =>
            e.Sales.UpdateDraftAsync(id, e.SalesInput(0m, 100m))); // zero quantity refused by the guard

        e.Ctx.ChangeTracker.Clear();
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        inv!.Notes.ShouldBe("original");
        inv.Lines.Single().Quantity.ToUnits().ShouldBe(1m);
    }

    [Fact]
    public async Task Sales_list_drafts_shows_drafts_only_newest_first_with_party_and_total()
    {
        await using var e = await Env.CreateAsync();
        var posted = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 10m));
        await e.Sales.PostAsync(posted, new PostSalesOptions());
        var older = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 20m));
        e.Clock.UtcNow = e.Clock.UtcNow.AddMinutes(1); // drafts list is newest-first
        var newer = await e.Sales.CreateDraftAsync(e.SalesInput(3m, 30m));

        var rows = await e.Sales.ListDraftsAsync();
        rows.Count.ShouldBe(2);
        rows[0].Id.ShouldBe(newer);
        rows[1].Id.ShouldBe(older);
        rows[0].PartyName.ShouldBe("عميل نقدي");
        rows[0].LineCount.ShouldBe(1);
        rows[0].Total.Piastres.ShouldBe(9000); // 3 x 30 pounds
    }

    [Fact]
    public async Task Sales_get_draft_reopens_with_lines_and_refuses_posted()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(e.SalesInput(2m, 25m));
        var draft = await e.Sales.GetDraftAsync(id);
        draft.Lines.Count.ShouldBe(1);

        await e.Sales.PostAsync(id, new PostSalesOptions());
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.GetDraftAsync(id));
        ex.Message.ShouldContain("مش مسودة");
    }

    [Fact]
    public async Task Sales_delete_draft_removes_it_and_its_lines_and_refuses_posted()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 100m));
        var lineId = (await e.Sales.GetDraftAsync(id)).Lines.Single().Id;

        await e.Sales.DeleteDraftAsync(id);
        e.Ctx.ChangeTracker.Clear();
        (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id)).ShouldBeNull();
        (await e.Ctx.SalesInvoiceLines.AnyAsync(l => l.Id == lineId)).ShouldBeFalse();

        var posted = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 100m));
        await e.Sales.PostAsync(posted, new PostSalesOptions());
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.DeleteDraftAsync(posted));
        ex.Message.ShouldContain("بتتلغى فقط");
    }

    [Fact]
    public async Task Sales_updated_draft_still_posts_with_one_number()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Sales.CreateDraftAsync(e.SalesInput(1m, 100m));
        await e.Sales.UpdateDraftAsync(id, e.SalesInput(2m, 60m));
        var result = await e.Sales.PostAsync(id, new PostSalesOptions());
        result.Number.ShouldNotBeNullOrEmpty();
        var inv = await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(id);
        inv!.Status.ShouldBe(DocumentStatus.Posted);
        inv.Total.Piastres.ShouldBe(12000);
    }

    [Fact]
    public async Task Purchase_update_draft_replaces_header_lines_and_charges()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Purchase.CreateDraftAsync(e.PurchaseInput(1m, 100m, "original"));

        var edited = e.PurchaseInput(2m, 40m, "edited") with
        {
            SupplierInvoiceNumber = "SUP-44",
            OtherCharges = 10m
        };
        await e.Purchase.UpdateDraftAsync(id, edited);

        e.Ctx.ChangeTracker.Clear();
        var inv = await e.Purchase.GetDraftAsync(id);
        inv.Notes.ShouldBe("edited");
        inv.SupplierInvoiceNumber.ShouldBe("SUP-44");
        inv.OtherCharges.Piastres.ShouldBe(1000);
        inv.Lines.Count.ShouldBe(1);
        inv.Total.Piastres.ShouldBe(8000);
        inv.GrandTotal.Piastres.ShouldBe(9000);
    }

    [Fact]
    public async Task Purchase_list_drafts_shows_drafts_only_with_supplier_name()
    {
        await using var e = await Env.CreateAsync();
        var posted = await e.Purchase.CreateDraftAsync(e.PurchaseInput(1m, 10m));
        await e.Purchase.PostAsync(posted);
        var draft = await e.Purchase.CreateDraftAsync(e.PurchaseInput(2m, 20m));

        var rows = await e.Purchase.ListDraftsAsync();
        rows.Count.ShouldBe(1);
        rows[0].Id.ShouldBe(draft);
        rows[0].PartyName.ShouldBe("مورد رئيسي");
        rows[0].Total.Piastres.ShouldBe(4000);
    }

    [Fact]
    public async Task Purchase_update_and_get_and_delete_refuse_posted_invoice()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Purchase.CreateDraftAsync(e.PurchaseInput(1m, 100m));
        await e.Purchase.PostAsync(id);

        (await Should.ThrowAsync<DomainException>(() => e.Purchase.UpdateDraftAsync(id, e.PurchaseInput(2m, 50m))))
            .Message.ShouldContain("التعديل على المسودات فقط");
        (await Should.ThrowAsync<DomainException>(() => e.Purchase.GetDraftAsync(id)))
            .Message.ShouldContain("مش مسودة");
        (await Should.ThrowAsync<DomainException>(() => e.Purchase.DeleteDraftAsync(id)))
            .Message.ShouldContain("بتتلغى فقط");
    }

    [Fact]
    public async Task Purchase_delete_draft_removes_it_and_its_lines()
    {
        await using var e = await Env.CreateAsync();
        var id = await e.Purchase.CreateDraftAsync(e.PurchaseInput(1m, 100m));
        var lineId = (await e.Purchase.GetDraftAsync(id)).Lines.Single().Id;

        await e.Purchase.DeleteDraftAsync(id);
        e.Ctx.ChangeTracker.Clear();
        (await new PurchaseInvoiceRepository(e.Ctx).GetWithLinesAsync(id)).ShouldBeNull();
        (await e.Ctx.PurchaseInvoiceLines.AnyAsync(l => l.Id == lineId)).ShouldBeFalse();
    }
}
