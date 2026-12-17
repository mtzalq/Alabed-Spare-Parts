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
/// PO-46 units 1..n: line snapshots (unit + factor frozen at entry), archive-not-delete for
/// used units, editor list rows, barcode uniqueness, and the v1.4 migration acceptance criteria.
/// </summary>
public class UnitsLifecycleTests
{
    public sealed class Env : IAsyncDisposable
    {
        public Microsoft.Data.Sqlite.SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public ICatalogRepository Cat = null!;
        public Guid Product, BaseUnit, BaseUnitRow, Warehouse, Customer;

        public static async Task<Env> CreateAsync()
        {
            var e = new Env(); e.Conn.Open();
            e.Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(e.Conn).Options);
            e.Ctx.Database.EnsureCreated();
            var clock = new FixedClock(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc));
            var c = e.Ctx; e.Cat = new CatalogRepository(c);
            ISettingsRepository set = new SettingsRepository(c); IUnitOfWork uow = new UnitOfWork(c);
            var seq = new DocumentSequenceRepository(c); var stock = new StockRepository(c);
            var sales = new SalesInvoiceRepository(c); var pur = new PurchaseInvoiceRepository(c);
            var pay = new PartyPaymentRepository(c);
            e.Catalog = new CatalogService(e.Cat, uow);
            e.Sales = new SalesInvoiceService(sales, pur, e.Cat, stock, seq, pay, set, uow, clock);
            e.BaseUnit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية 30205", e.BaseUnit);
            await TestStock.SeedAsync(c, e.Product);
            e.BaseUnitRow = (await e.Cat.GetProductWithUnitsAsync(e.Product))!.Units.Single().Id;
            return e;
        }

        public async Task<Guid> AddCarton(decimal factor)
        {
            var cartonId = (await Cat.ListUnitsAsync()).FirstOrDefault(u => u.Name == "كرتونة")?.Id
                ?? await Catalog.CreateUnitAsync("كرتونة");
            await Catalog.AddProductUnitAsync(Product, cartonId, factor);
            return (await Cat.GetProductWithUnitsAsync(Product))!.Units.Single(u => u.UnitId == cartonId).Id;
        }

        public async Task<Guid> PostSale(Guid productUnitRow, decimal qty, decimal price)
        {
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                new DateOnly(2026, 11, 29), Customer, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, productUnitRow, qty, price)]));
            await Sales.PostAsync(id, new PostSalesOptions());
            return id;
        }

        public ValueTask DisposeAsync() => Conn.DisposeAsync();
    }

    [Fact]
    public async Task Line_snapshot_is_frozen_when_the_factor_changes_later()
    {
        await using var e = await Env.CreateAsync();
        var cartonRow = await e.AddCarton(12m);
        var inv = await e.PostSale(cartonRow, 2m, 120m);

        await e.Catalog.UpdateProductUnitAsync(e.Product, cartonRow, 24m, null);

        e.Ctx.ChangeTracker.Clear();
        var line = (await new SalesInvoiceRepository(e.Ctx).GetWithLinesAsync(inv))!.Lines.Single();
        line.UnitName.ShouldBe("كرتونة");                       // snapshot, not the live join
        line.UnitConversionFactor!.Value.ToUnits().ShouldBe(12m); // the factor at entry
        line.BaseQuantity.ToUnits().ShouldBe(24m);              // stock math unchanged
        (await e.Cat.GetProductWithUnitsAsync(e.Product))!.Units
            .Single(u => u.Id == cartonRow).ConversionFactor.ToUnits().ShouldBe(24m); // new factor for new docs
    }

    [Fact]
    public async Task Editor_rows_list_base_first_with_names_and_flags()
    {
        await using var e = await Env.CreateAsync();
        var cartonRow = await e.AddCarton(12m);
        var rows = await e.Catalog.GetProductUnitsAsync(e.Product);
        rows.Count.ShouldBe(2);
        rows[0].IsBase.ShouldBeTrue();
        rows[0].UnitName.ShouldBe("قطعة");
        rows[0].ConversionFactor.ShouldBe(1m);
        rows[1].ProductUnitId.ShouldBe(cartonRow);
        rows[1].UnitName.ShouldBe("كرتونة");
        rows[1].ConversionFactor.ShouldBe(12m);
        rows[1].IsArchived.ShouldBeFalse();
    }

    [Fact]
    public async Task Remove_unused_unit_deletes_with_its_prices_used_unit_archives_base_refused()
    {
        await using var e = await Env.CreateAsync();
        var cartonRow = await e.AddCarton(12m);
        var list = await e.Catalog.CreatePriceListAsync("عام");
        await e.Catalog.SetProductUnitPriceAsync(cartonRow, list, 120m);

        // Unused: hard delete, prices go with it.
        (await e.Catalog.RemoveProductUnitAsync(e.Product, cartonRow))
            .ShouldBe(CatalogService.ProductUnitRemoveResult.Deleted);
        (await e.Cat.GetProductWithUnitsAsync(e.Product))!.Units.Count.ShouldBe(1);
        (await e.Cat.GetPriceAsync(cartonRow, list)).ShouldBeNull();

        // Used in a document: archived, not deleted.
        var dozenRow = await e.AddCarton(12m);
        await e.PostSale(dozenRow, 1m, 100m);
        (await e.Catalog.RemoveProductUnitAsync(e.Product, dozenRow))
            .ShouldBe(CatalogService.ProductUnitRemoveResult.Archived);
        var archived = (await e.Cat.GetProductWithUnitsAsync(e.Product))!.Units.Single(u => u.Id == dozenRow);
        archived.IsArchived.ShouldBeTrue();

        // Archived unit refused at entry.
        var ex = await Should.ThrowAsync<DomainException>(() => e.PostSale(dozenRow, 1m, 100m));
        ex.Message.ShouldContain("مؤرشفة");

        // Base unit never removed.
        (await Should.ThrowAsync<DomainException>(() => e.Catalog.RemoveProductUnitAsync(e.Product, e.BaseUnitRow)))
            .Message.ShouldContain("وحدة الأساس");
    }

    [Fact]
    public async Task Barcode_uniqueness_across_units_and_products()
    {
        await using var e = await Env.CreateAsync();
        var cartonRow = await e.AddCarton(12m);
        await e.Catalog.UpdateProductUnitAsync(e.Product, cartonRow, 12m, "BC-9");

        var other = await e.Catalog.CreateProductAsync("P2", "فلتر", e.BaseUnit, barcode: "BC-10");
        await TestStock.SeedAsync(e.Ctx, other);
        var otherUnitRow = (await e.Cat.GetProductWithUnitsAsync(other))!.Units.Single().Id;

        (await Should.ThrowAsync<DomainException>(() =>
            e.Catalog.UpdateProductUnitAsync(other, otherUnitRow, 1m, "BC-9")))
            .Message.ShouldContain("مستخدم");
        (await Should.ThrowAsync<DomainException>(() =>
            e.Catalog.UpdateProductUnitAsync(e.Product, cartonRow, 12m, "BC-10"))) // another product's barcode
            .Message.ShouldContain("مستخدم");
        // Same value on the same unit is fine (idempotent save).
        await e.Catalog.UpdateProductUnitAsync(e.Product, cartonRow, 12m, "BC-9");
    }

    [Fact]
    public async Task V14_migration_meets_the_PO_46_acceptance_criteria()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "schema-v1.4.sql"));
        await Exec(conn, script);
        // v1.4-shaped data: two products (one unit each, قطعة factor 1000), one posted invoice 2 x 10.00.
        var unitId = Guid.NewGuid(); var productId = Guid.NewGuid(); var productUnitId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid(); var lineId = Guid.NewGuid(); var whId = Guid.NewGuid(); var customerId = Guid.NewGuid();
        // Raw-SQL seeds must write Guids UPPERCASE to match EF Core's SQLite Guid TEXT mapping,
        // otherwise later EF equality lookups (SingleAsync(p => p.Id == productId)) miss the rows.
        string U(Guid g) => g.ToString().ToUpperInvariant();
        await Exec(conn, $"""
            INSERT INTO Units (Id, Name, IsActive) VALUES ('{U(unitId)}', 'قطعة', 1);
            INSERT INTO Warehouses (Id, Name, IsActive) VALUES ('{U(whId)}', 'الرئيسي', 1);
            INSERT INTO Parties (Id, Code, Name, Type, Phone, Address, CreditLimit, DefaultPriceListId, IsActive)
                VALUES ('{U(customerId)}', 'C1', 'عادل', 1, NULL, NULL, NULL, NULL, 1);
            INSERT INTO Products (Id, Code, Name, Barcode, CategoryId, BaseUnitId, IsActive, TracksExpiry, MinStock)
                VALUES ('{U(productId)}', 'P-A', 'بلية', 'BC-1', NULL, '{U(unitId)}', 1, 0, NULL);
            INSERT INTO ProductUnits (Id, ProductId, UnitId, ConversionFactor, Barcode)
                VALUES ('{U(productUnitId)}', '{U(productId)}', '{U(unitId)}', 1000, NULL);
            INSERT INTO Products (Id, Code, Name, Barcode, CategoryId, BaseUnitId, IsActive, TracksExpiry, MinStock)
                VALUES ('{U(Guid.NewGuid())}', 'P-B', 'فلتر', 'BC-2', NULL, '{U(unitId)}', 1, 0, NULL);
            INSERT INTO SalesInvoices (Id, Number, Date, DueDate, CustomerId, PriceListId, WarehouseId,
                    Subtotal, DiscountKind, DiscountValue, DiscountAmount, Total, PaidAmount,
                    PaymentStatus, Status, Notes, ReceivedAmount, CreatedAt, PostedAt, VoidedAt, VoidReason)
                VALUES ('{U(invoiceId)}', '1', '2026-09-15', NULL, '{U(customerId)}', NULL, '{U(whId)}',
                    2000, 0, 0, 0, 2000, 0, 1, 2, NULL, NULL, '2026-09-15T10:00:00', '2026-09-15T10:00:00', NULL, NULL);
            INSERT INTO SalesInvoiceLines (Id, InvoiceId, LineNo, ProductId, ProductUnitId, BatchId,
                    ProductName, Quantity, BaseQuantity, UnitPrice, DiscountKind, DiscountValue,
                    DiscountAmount, LineTotal, Description)
                VALUES ('{U(lineId)}', '{U(invoiceId)}', 1, '{U(productId)}', '{U(productUnitId)}', NULL,
                    'بلية', 2000, 2000, 1000, 0, 0, 0, 2000, NULL);
            """);

        await using var ctx = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);

        // (1) product count unchanged, (2) exactly one unit per product with factor 1.
        (await ctx.Products.CountAsync()).ShouldBe(2);
        var units = await ctx.ProductUnits.ToListAsync();
        units.Count.ShouldBe(2);
        units.ShouldAllBe(u => u.ConversionFactor.Thousandths == 1000);
        // (3) barcode still linked: the product barcode carried onto unit 1, products untouched.
        units.Single(u => u.ProductId == productId).Barcode.ShouldBe("BC-1");
        (await ctx.Products.SingleAsync(p => p.Id == productId)).Barcode.ShouldBe("BC-1");
        // (4) old invoice opens with the same unit and price.
        var inv = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(invoiceId);
        inv!.Total.Piastres.ShouldBe(2000);
        var line = inv.Lines.Single();
        line.UnitName.ShouldBe("قطعة");
        line.UnitConversionFactor!.Value.Thousandths.ShouldBe(1000);
        line.UnitPrice.Piastres.ShouldBe(1000);
        line.BaseQuantity.Thousandths.ShouldBe(2000);
    }

    private static async Task Exec(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
