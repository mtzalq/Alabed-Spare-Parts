using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Reviewer #23: the versioned schema upgrade ladder. Builds a database from the FROZEN v1.4-era
/// schema (Assets/schema-v1.4.sql, generated once from the v1.4 EF model via GenerateCreateScript),
/// fills it with data in the old shape (no IsCash column, no Cheques/Expenses/... tables), then
/// runs SchemaUpgrades.UpgradeToCurrentAsync and proves: the version is stamped, every missing
/// table/column was created, old data survived byte-for-byte, and the upgraded database serves
/// current code (a report reads the old invoice). Also pins the failure-resume contract: a step
/// that cannot apply (legacy duplicate barcodes) does not stop the ladder but holds the version
/// at the failed step so it is retried next start.
/// </summary>
public class SchemaUpgradePathTests
{
    private static string V14Script =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "schema-v1.4.sql"));

    // The index shipped mid-life (slice 8): databases older than that have the v1.4 tables but no
    // unique barcode index, and may carry legacy duplicates. Simulate them by stripping the index.
    private static string V14ScriptWithoutBarcodeIndex =>
        V14Script.Replace("CREATE UNIQUE INDEX \"ux_products_barcode\" ON \"Products\" (\"Barcode\") WHERE [Barcode] IS NOT NULL;", "");

    private static async Task ExecAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static readonly Guid UnitId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid WhId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CashId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid CustomerId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ProductId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid ProductUnitId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid InvoiceId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid LineId = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid MovementId = Guid.Parse("99999999-9999-9999-9999-999999999999");

    /// <summary>v1.4-shaped data: posted invoice 2 x 10.00 (2000 piastres) + opening stock of 100 at 1.50.</summary>
    private static async Task SeedV14DataAsync(SqliteConnection conn, bool duplicateBarcodes = false)
    {
        var barcode2 = duplicateBarcodes ? "BC-1" : "BC-2";
        await ExecAsync(conn, $"""
            INSERT INTO Units (Id, Name, IsActive) VALUES ('{UnitId}', 'قطعة', 1);
            INSERT INTO Warehouses (Id, Name, IsActive) VALUES ('{WhId}', 'الرئيسي', 1);
            INSERT INTO PaymentMethods (Id, Name, IsActive) VALUES ('{CashId}', 'نقدي', 1);
            INSERT INTO Parties (Id, Code, Name, Type, Phone, Address, CreditLimit, DefaultPriceListId, IsActive)
                VALUES ('{CustomerId}', 'C1', 'عادل', 1, NULL, NULL, NULL, NULL, 1);
            INSERT INTO Products (Id, Code, Name, Barcode, CategoryId, BaseUnitId, IsActive, TracksExpiry, MinStock)
                VALUES ('{ProductId}', 'P-A', 'بلية', 'BC-1', NULL, '{UnitId}', 1, 0, NULL);
            INSERT INTO ProductUnits (Id, ProductId, UnitId, ConversionFactor, Barcode)
                VALUES ('{ProductUnitId}', '{ProductId}', '{UnitId}', 1000, NULL);
            INSERT INTO Products (Id, Code, Name, Barcode, CategoryId, BaseUnitId, IsActive, TracksExpiry, MinStock)
                VALUES ('{Guid.NewGuid()}', 'P-B', 'فلتر', '{barcode2}', NULL, '{UnitId}', 1, 0, NULL);
            INSERT INTO SalesInvoices (Id, Number, Date, DueDate, CustomerId, PriceListId, WarehouseId,
                    Subtotal, DiscountKind, DiscountValue, DiscountAmount, Total, PaidAmount,
                    PaymentStatus, Status, Notes, ReceivedAmount, CreatedAt, PostedAt, VoidedAt, VoidReason)
                VALUES ('{InvoiceId}', '1', '2026-09-15', NULL, '{CustomerId}', NULL, '{WhId}',
                    2000, 0, 0, 0, 2000, 0, 1, 2, NULL, NULL, '2026-09-15T10:00:00', '2026-09-15T10:00:00', NULL, NULL);
            INSERT INTO SalesInvoiceLines (Id, InvoiceId, LineNo, ProductId, ProductUnitId, BatchId,
                    ProductName, Quantity, BaseQuantity, UnitPrice, DiscountKind, DiscountValue,
                    DiscountAmount, LineTotal, Description)
                VALUES ('{LineId}', '{InvoiceId}', 1, '{ProductId}', '{ProductUnitId}', NULL,
                    'بلية', 2000, 2000, 1000, 0, 0, 0, 2000, NULL);
            INSERT INTO StockMovements (Id, ProductId, WarehouseId, BatchId, BaseQuantity, UnitCost,
                    CostUnknown, MovementType, SourceDocType, SourceDocId, Date, CreatedAt)
                VALUES ('{MovementId}', '{ProductId}', '{WhId}', NULL, 100000, 150, 0, 6, 7,
                    '{ProductId}', '2026-09-01T10:00:00', '2026-09-01T10:00:00');
            INSERT INTO StockMovements (Id, ProductId, WarehouseId, BatchId, BaseQuantity, UnitCost,
                    CostUnknown, MovementType, SourceDocType, SourceDocId, Date, CreatedAt)
                VALUES ('{Guid.NewGuid()}', '{ProductId}', '{WhId}', NULL, -2000, 150, 0, 3, 1,
                    '{InvoiceId}', '2026-09-15T10:00:00', '2026-09-15T10:00:00');
            INSERT INTO DocumentSequences (DocType, LastNumber) VALUES (1, 1);
            """);
    }

    private static AlabedDbContext OpenCurrent(SqliteConnection conn) =>
        new(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);

    private static async Task<bool> TableExistsAsync(AlabedDbContext ctx, string table)
    {
        await using var cmd = ctx.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}'";
        if (ctx.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
            await ctx.Database.OpenConnectionAsync();
        return Convert.ToInt64(await cmd.ExecuteScalarAsync()) > 0;
    }

    [Fact]
    public async Task V14_database_upgrades_to_current_with_data_preserved()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await ExecAsync(conn, V14Script);
        await SeedV14DataAsync(conn);

        await using var ctx = OpenCurrent(conn);
        (await SchemaUpgrades.GetUserVersionAsync(ctx)).ShouldBe(0); // v1.4 never stamped a version

        var appliedTo = await SchemaUpgrades.UpgradeToCurrentAsync(ctx);
        appliedTo.ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await SchemaUpgrades.GetUserVersionAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);

        // Every table/column the v1.4 schema lacked is now present.
        foreach (var table in new[]
                 {
                     "Cheques", "Expenses", "IncomeVouchers", "Installments",
                     "StockCountSessions", "StockCountLines", "StockTransfers", "StockTransferLines",
                     "TreasuryTransfers",
                 })
            (await TableExistsAsync(ctx, table)).ShouldBeTrue($"{table} should have been created");

        // Old data survived and reads through the CURRENT context.
        ICatalogRepository catalog = new CatalogRepository(ctx);
        (await catalog.GetPartyAsync(CustomerId))!.Name.ShouldBe("عادل");
        var product = await catalog.GetProductWithUnitsAsync(ProductId);
        product!.Name.ShouldBe("بلية");
        product.Units.Single().Id.ShouldBe(ProductUnitId);
        (await catalog.GetPaymentMethodAsync(CashId))!.IsCash.ShouldBeTrue(
            "pre-IsCash containers were all physical drawers: the column lands DEFAULT 1");

        var invoice = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(InvoiceId);
        invoice!.Total.Piastres.ShouldBe(2000);
        invoice.Lines.Single().LineTotal.Piastres.ShouldBe(2000);
        invoice.Status.ShouldBe(DocumentStatus.Posted);

        // The upgraded database serves current code: the report sees the old invoice and old stock.
        var stock = new StockRepository(ctx);
        StockLedger.Replay(await stock.GetMovementsAsync(ProductId, WhId))
            .QuantityOnHand.ShouldBe(Quantity.FromUnits(98m)); // 100 opening - 2 sold
        var reports = new ReportsService(catalog, new SalesInvoiceRepository(ctx),
            new PurchaseInvoiceRepository(ctx), new PartyPaymentRepository(ctx),
            new ExpenseRepository(ctx), new ChequeRepository(ctx), stock,
            new PartyLedgerService(catalog, new SalesInvoiceRepository(ctx),
                new PurchaseInvoiceRepository(ctx), new PartyPaymentRepository(ctx),
                salesReturns: new SalesReturnRepository(ctx),
                purchaseReturns: new PurchaseReturnRepository(ctx)),
            new IncomeVoucherRepository(ctx), new TreasuryTransferRepository(ctx),
            salesReturns: new SalesReturnRepository(ctx));
        var profit = await reports.GetSalesAndProfitAsync(new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30));
        profit.TotalRevenue.Piastres.ShouldBe(2000);
        profit.TotalCost.Piastres.ShouldBe(300); // 2 units at the 1.50 opening cost
        profit.ByItem.Single().ProductId.ShouldBe(ProductId);

        // Numbering continues from the old sequence, not from zero.
        (await new DocumentSequenceRepository(ctx).NextNumberAsync(DocumentKind.SalesInvoice, default)).ShouldBe(2);

        // And the whole ladder is idempotent on an already-current database.
        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await SchemaUpgrades.GetUserVersionAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
    }

    [Fact]
    public async Task A_step_that_cannot_apply_holds_the_version_but_does_not_stop_the_ladder()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await ExecAsync(conn, V14ScriptWithoutBarcodeIndex);
        await SeedV14DataAsync(conn, duplicateBarcodes: true);

        await using var ctx = OpenCurrent(conn);
        var appliedTo = await SchemaUpgrades.UpgradeToCurrentAsync(ctx);
        appliedTo.ShouldBe(1, "the barcode-index step refused (legacy duplicates), so the version stays below it");
        (await SchemaUpgrades.GetUserVersionAsync(ctx)).ShouldBe(1);

        // The refusal did not starve the later steps: they applied and will no-op on retry.
        (await TableExistsAsync(ctx, "StockCountSessions")).ShouldBeTrue();
        (await TableExistsAsync(ctx, "Cheques")).ShouldBeTrue();
        (await TableExistsAsync(ctx, "Installments")).ShouldBeTrue();

        // After the duplicates are cleaned up the next start finishes the ladder.
        await ExecAsync(conn, "UPDATE Products SET Barcode = 'BC-2-fixed' WHERE Code = 'P-B'");
        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await SchemaUpgrades.GetUserVersionAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
    }

    [Fact]
    public async Task Fresh_database_reaches_the_current_version_through_the_ladder()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var ctx = OpenCurrent(conn);
        await ctx.Database.EnsureCreatedAsync();

        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await SchemaUpgrades.GetUserVersionAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
    }
}
