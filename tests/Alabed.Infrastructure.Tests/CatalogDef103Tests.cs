using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>DEF-103 / T-INV-14a: atomic product creation, duplicate-name lookup, update, archive/unarchive.</summary>
public class CatalogDef103Tests
{
    private static (AlabedDbContext Ctx, Microsoft.Data.Sqlite.SqliteConnection Conn) CreateContext()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        conn.Open();
        var options = new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options;
        var ctx = new AlabedDbContext(options);
        ctx.Database.EnsureCreated();
        return (ctx, conn);
    }

    private static CatalogService BuildCatalog(AlabedDbContext ctx) =>
        new(new CatalogRepository(ctx), new UnitOfWork(ctx));

    private static async Task<(CatalogService Catalog, Guid BaseUnitId, Guid BoxUnitId)> Seed(AlabedDbContext ctx)
    {
        var catalog = BuildCatalog(ctx);
        var baseUnitId = await catalog.CreateUnitAsync("قطعة");
        var boxUnitId = await catalog.CreateUnitAsync("علبة");
        await catalog.CreatePriceListAsync("الأساسية", isDefault: true);
        return (catalog, baseUnitId, boxUnitId);
    }

    [Fact]
    public async Task Create_atomic_full_payload_saves_product_units_aliases_price_minstock()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var (catalog, baseUnitId, boxUnitId) = await Seed(ctx);

        var productId = await catalog.CreateProductAsync(
            name: "بلية سكوتر",
            code: null, // auto-generated
            barcode: "6221001",
            oem: "OEM-7788",
            aliases: ["بلية صغيرة", "بلية"],
            units: [new CatalogService.ProductUnitInput(baseUnitId, 1m),
                    new CatalogService.ProductUnitInput(boxUnitId, 12m)],
            minStock: 5m,
            salePrice: 12.5m);

        var product = await new CatalogRepository(ctx).GetProductWithUnitsAsync(productId);
        product.ShouldNotBeNull();
        product.Code.ShouldStartWith("P-");
        product.Units.Count.ShouldBe(2);
        product.Units.Single(u => u.UnitId == boxUnitId).ConversionFactor.Thousandths.ShouldBe(12000);
        product.MinStock!.Value.Thousandths.ShouldBe(5000);

        var aliases = (await new CatalogRepository(ctx).ListAliasesAsync()).Where(a => a.ProductId == productId).ToList();
        aliases.Select(a => a.Alias).ShouldBe(["بلية صغيرة", "بلية", "OEM-7788"], ignoreOrder: true);

        var list = (await new CatalogRepository(ctx).ListPriceListsAsync()).Single(l => l.IsDefault);
        var baseProductUnit = product.Units.Single(u => u.UnitId == baseUnitId);
        var price = await new CatalogRepository(ctx).GetPriceAsync(baseProductUnit.Id, list.Id);
        price.ShouldNotBeNull();
        price.SalePrice.ToPounds().ShouldBe(12.5m);
    }

    [Fact]
    public async Task Create_forced_failure_validation_leaves_nothing_behind()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var (catalog, baseUnitId, _) = await Seed(ctx);

        await Should.ThrowAsync<DomainException>(() => catalog.CreateProductAsync(
            name: "صنف فاشل",
            code: null, barcode: "6222002", oem: "OEM-X",
            aliases: ["اسم بديل"],
            units: [new CatalogService.ProductUnitInput(baseUnitId, 1m),
                    new CatalogService.ProductUnitInput(Guid.NewGuid(), 12m)], // unknown unit
            minStock: 1m, salePrice: 9m));

        (await ctx.Products.CountAsync()).ShouldBe(0);
        (await ctx.ProductUnits.CountAsync()).ShouldBe(0);
        (await ctx.ProductAliases.CountAsync()).ShouldBe(0);
        (await ctx.ProductUnitPrices.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Create_forced_failure_duplicate_barcode_leaves_nothing_behind()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var (catalog, baseUnitId, boxUnitId) = await Seed(ctx);

        await catalog.CreateProductAsync("أول", null, "6223003", null, [],
            [new CatalogService.ProductUnitInput(baseUnitId, 1m)], null, 3m);
        var productsBefore = await ctx.Products.CountAsync();

        await Should.ThrowAsync<DomainException>(() => catalog.CreateProductAsync(
            name: "ثاني",
            code: null, barcode: "6223003", oem: "OEM-DUP",
            aliases: ["اسم بديل"],
            units: [new CatalogService.ProductUnitInput(baseUnitId, 1m),
                    new CatalogService.ProductUnitInput(boxUnitId, 6m)],
            minStock: 2m, salePrice: 7m));

        (await ctx.Products.CountAsync()).ShouldBe(productsBefore);
        (await ctx.ProductAliases.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Duplicate_name_lookup_matches_after_arabic_normalization()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var (catalog, baseUnitId, _) = await Seed(ctx);

        await catalog.CreateProductAsync("إطار  كبير", null, null, null, [],
            [new CatalogService.ProductUnitInput(baseUnitId, 1m)], null, null);
        await catalog.CreateProductAsync("بوجيه", null, null, null, [],
            [new CatalogService.ProductUnitInput(baseUnitId, 1m)], null, null);

        // hamza variant + extra whitespace + tatweel all normalize to the same string
        var hits = await catalog.FindProductsByNameAsync("اطـار كبير");
        hits.Count.ShouldBe(1);
        hits[0].Name.ShouldBe("إطار  كبير");

        (await catalog.FindProductsByNameAsync("بوجيه")).Count.ShouldBe(1);
        (await catalog.FindProductsByNameAsync("غير موجود")).Count.ShouldBe(0);
    }

    [Fact]
    public async Task Update_changes_fields_price_and_replaces_aliases()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var (catalog, baseUnitId, _) = await Seed(ctx);
        var repo = new CatalogRepository(ctx);

        var productId = await catalog.CreateProductAsync("قديم", null, "6224004", "OEM-OLD",
            ["اسم قديم"], [new CatalogService.ProductUnitInput(baseUnitId, 1m)], 1m, 10m);

        await catalog.UpdateProductAsync(productId, "جديد", "6224005", "OEM-NEW",
            ["اسم جديد ١", "اسم جديد ٢"], 7m, 15m);

        var product = await repo.GetProductWithUnitsAsync(productId);
        product!.Name.ShouldBe("جديد");
        product.Barcode.ShouldBe("6224005");
        product.MinStock!.Value.Thousandths.ShouldBe(7000);

        var aliases = (await repo.ListAliasesAsync()).Where(a => a.ProductId == productId).ToList();
        aliases.Select(a => a.Alias).ShouldBe(["اسم جديد ١", "اسم جديد ٢", "OEM-NEW"], ignoreOrder: true);

        var list = (await repo.ListPriceListsAsync()).Single(l => l.IsDefault);
        var baseProductUnit = product.Units.Single(u => u.UnitId == baseUnitId);
        (await repo.GetPriceAsync(baseProductUnit.Id, list.Id))!.SalePrice.ToPounds().ShouldBe(15m);
    }

    [Fact]
    public async Task Archive_hides_from_search_and_sales_unarchive_restores()
    {
        var (ctx, conn) = CreateContext();
        await using var _ = conn;
        var (catalog, baseUnitId, _) = await Seed(ctx);
        var clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository catalogRepo = new CatalogRepository(ctx);
        IUnitOfWork uow = new UnitOfWork(ctx);
        var sales = new SalesInvoiceService(
            new SalesInvoiceRepository(ctx), new PurchaseInvoiceRepository(ctx), catalogRepo,
            new StockRepository(ctx), new DocumentSequenceRepository(ctx),
            new PartyPaymentRepository(ctx), new SettingsRepository(ctx), uow, clock);

        var warehouseId = await catalog.CreateWarehouseAsync("المخزن");
        var customerId = await catalog.CreatePartyAsync("C-1", "عميل", PartyType.Customer);
        var productId = await catalog.CreateProductAsync("بلية", null, null, null, [],
            [new CatalogService.ProductUnitInput(baseUnitId, 1m)], null, 5m);
        var productUnitId = (await catalogRepo.GetProductWithUnitsAsync(productId))!.Units.First().Id;

        (await catalogRepo.SearchProductsAsync("بلية")).ShouldContain(p => p.Id == productId);

        await catalog.ArchiveProductAsync(productId);

        // hidden from search, still in history
        (await catalogRepo.SearchProductsAsync("بلية")).ShouldNotContain(p => p.Id == productId);
        (await catalogRepo.ListProductsAsync()).ShouldContain(p => p.Id == productId);

        // refused at the sales draft
        await Should.ThrowAsync<DomainException>(() => sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), customerId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 1m, 5m)])));

        await catalog.UnarchiveProductAsync(productId);
        (await catalogRepo.SearchProductsAsync("بلية")).ShouldContain(p => p.Id == productId);
        var draftId = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), customerId, null, warehouseId, null, null,
            [new InvoiceLineInput(productId, productUnitId, 1m, 5m)]));
        draftId.ShouldNotBe(Guid.Empty);
    }
}

/// <summary>PO: an archived product stays visible in history (invoices, movements, statements, profit/top-items);
/// stock valuation keeps it while it has stock on hand; low-stock hides it.</summary>
public class CatalogArchivedVisibilityTests
{
    [Fact]
    public async Task Archived_item_stays_in_history_and_valuation_but_leaves_low_stock()
    {
        await using var e = await ReportTests.Env.CreateAsync();
        var today = new DateOnly(2026, 11, 27);

        await e.Catalog.SetProductMinStockAsync(e.Product, 10m);
        await e.BuyAndSellAsync(10m, 6m, 3m, 10m); // on hand 7 @ 6 -> below min 10

        // before archive: low stock lists it
        (await e.Reports.GetLowStockAsync()).ShouldContain(r => r.ProductId == e.Product);

        await e.Catalog.ArchiveProductAsync(e.Product);

        // valuation keeps it while on hand > 0
        var valuation = await e.Reports.GetStockValuationAsync();
        valuation.ShouldContain(r => r.ProductId == e.Product);
        valuation.Single(r => r.ProductId == e.Product).OnHand.Thousandths.ShouldBe(7000);

        // low stock hides it
        (await e.Reports.GetLowStockAsync()).ShouldNotContain(r => r.ProductId == e.Product);

        // historical profit and top items keep it
        (await e.Reports.GetSalesAndProfitAsync(today, today)).ByItem
            .ShouldContain(i => i.ProductId == e.Product);
        (await e.Reports.GetTopItemsAsync(today, today))
            .ShouldContain(i => i.ProductId == e.Product);

        // customer statement still lists the sale
        var statement = await e.Reports.GetPartyStatementAsync(e.Customer);
        statement.Statement.Entries.ShouldContain(en => en.DocumentKindValue == DocumentKind.SalesInvoice);

        // the old invoice still shows the product name on its lines
        var posted = await new SalesInvoiceRepository(e.Ctx).ListPostedWithLinesAsync(today, today);
        posted.SelectMany(i => i.Lines).ShouldContain(l => l.ProductId == e.Product && l.ProductName == "بلية");

        // stock movements still reference it
        var movements = await new StockRepository(e.Ctx).ListAllMovementsAsync();
        movements.ShouldContain(m => m.ProductId == e.Product);

        // unarchive restores the low-stock row
        await e.Catalog.UnarchiveProductAsync(e.Product);
        (await e.Reports.GetLowStockAsync()).ShouldContain(r => r.ProductId == e.Product);
    }

    [Fact]
    public async Task Valuation_hides_archived_product_with_zero_on_hand()
    {
        await using var e = await ReportTests.Env.CreateAsync();
        await e.BuyAndSellAsync(5m, 6m, 5m, 10m); // sell everything -> on hand 0

        (await e.Reports.GetStockValuationAsync()).ShouldContain(r => r.ProductId == e.Product);

        await e.Catalog.ArchiveProductAsync(e.Product);
        (await e.Reports.GetStockValuationAsync()).ShouldNotContain(r => r.ProductId == e.Product);
    }
}
