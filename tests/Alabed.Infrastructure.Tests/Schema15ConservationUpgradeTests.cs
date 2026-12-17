using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// TESTER schema15 upgrade extension beyond the v37 ladder tests: a v14 database carrying a REAL
/// legacy residue (the pre-PO-58 drift: snapped unit cost vs running average) is upgraded to 15,
/// then keeps trading. Pinned contract:
///  - old rows keep NULL CostAmount and replay through the legacy average path (no rewriting);
///  - the sole-line legacy sale issues get SourceLineId backfilled by the migration;
///  - NEW outflows after the upgrade are stamped exactly;
///  - the pre-upgrade drift D stays FROZEN at its historical value: new exact stamping neither
///    grows nor repairs it; a full draw closes the pool at 0/0 with D unchanged;
///  - mixed legacy+stamped replay never needs the zero clamp on the stamped part.
/// </summary>
public class Schema15ConservationUpgradeTests
{
    private static string V14Script =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "schema-v1.4.sql"));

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
    private static readonly Guid InvoiceA = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid LineA = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid InvoiceB = Guid.Parse("77777777-7777-7777-7777-777777777778");
    private static readonly Guid LineB = Guid.Parse("88888888-8888-8888-8888-888888888889");

    /// <summary>
    /// v14-shaped pool with real drift: opening 10 @ 5000 (50000), legacy sale 1 @ 5000,
    /// opening 10 @ 20000 (pool 19 / 245000, avg 12894.7), legacy sale 3 @ snapped 12895 (COGS 38685
    /// vs ledger deduction 38684): the historical D = +1 piastre residue, pre-upgrade.
    /// </summary>
    private static async Task SeedV14WithDriftAsync(SqliteConnection conn)
    {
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
            INSERT INTO StockMovements (Id, ProductId, WarehouseId, BatchId, BaseQuantity, UnitCost,
                    CostUnknown, MovementType, SourceDocType, SourceDocId, Date, CreatedAt)
                VALUES ('{Guid.NewGuid()}', '{ProductId}', '{WhId}', NULL, 10000, 5000, 0, 6, 7,
                    '{ProductId}', '2026-09-01T10:00:00', '2026-09-01T10:00:00');
            INSERT INTO SalesInvoices (Id, Number, Date, DueDate, CustomerId, PriceListId, WarehouseId,
                    Subtotal, DiscountKind, DiscountValue, DiscountAmount, Total, PaidAmount,
                    PaymentStatus, Status, Notes, ReceivedAmount, CreatedAt, PostedAt, VoidedAt, VoidReason)
                VALUES ('{InvoiceA}', '1', '2026-09-02', NULL, '{CustomerId}', NULL, '{WhId}',
                    5000, 0, 0, 0, 5000, 0, 1, 2, NULL, NULL, '2026-09-02T10:00:00', '2026-09-02T10:00:00', NULL, NULL);
            INSERT INTO SalesInvoiceLines (Id, InvoiceId, LineNo, ProductId, ProductUnitId, BatchId,
                    ProductName, Quantity, BaseQuantity, UnitPrice, DiscountKind, DiscountValue,
                    DiscountAmount, LineTotal, Description)
                VALUES ('{LineA}', '{InvoiceA}', 1, '{ProductId}', '{ProductUnitId}', NULL,
                    'بلية', 1000, 1000, 5000, 0, 0, 0, 5000, NULL);
            INSERT INTO StockMovements (Id, ProductId, WarehouseId, BatchId, BaseQuantity, UnitCost,
                    CostUnknown, MovementType, SourceDocType, SourceDocId, Date, CreatedAt)
                VALUES ('{Guid.NewGuid()}', '{ProductId}', '{WhId}', NULL, -1000, 5000, 0, 3, 1,
                    '{InvoiceA}', '2026-09-02T10:00:00', '2026-09-02T10:00:00');
            INSERT INTO StockMovements (Id, ProductId, WarehouseId, BatchId, BaseQuantity, UnitCost,
                    CostUnknown, MovementType, SourceDocType, SourceDocId, Date, CreatedAt)
                VALUES ('{Guid.NewGuid()}', '{ProductId}', '{WhId}', NULL, 10000, 20000, 0, 6, 7,
                    '{ProductId}', '2026-09-03T10:00:00', '2026-09-03T10:00:00');
            INSERT INTO SalesInvoices (Id, Number, Date, DueDate, CustomerId, PriceListId, WarehouseId,
                    Subtotal, DiscountKind, DiscountValue, DiscountAmount, Total, PaidAmount,
                    PaymentStatus, Status, Notes, ReceivedAmount, CreatedAt, PostedAt, VoidedAt, VoidReason)
                VALUES ('{InvoiceB}', '2', '2026-09-04', NULL, '{CustomerId}', NULL, '{WhId}',
                    15000, 0, 0, 0, 15000, 0, 1, 2, NULL, NULL, '2026-09-04T10:00:00', '2026-09-04T10:00:00', NULL, NULL);
            INSERT INTO SalesInvoiceLines (Id, InvoiceId, LineNo, ProductId, ProductUnitId, BatchId,
                    ProductName, Quantity, BaseQuantity, UnitPrice, DiscountKind, DiscountValue,
                    DiscountAmount, LineTotal, Description)
                VALUES ('{LineB}', '{InvoiceB}', 1, '{ProductId}', '{ProductUnitId}', NULL,
                    'بلية', 3000, 3000, 5000, 0, 0, 0, 15000, NULL);
            INSERT INTO StockMovements (Id, ProductId, WarehouseId, BatchId, BaseQuantity, UnitCost,
                    CostUnknown, MovementType, SourceDocType, SourceDocId, Date, CreatedAt)
                VALUES ('{Guid.NewGuid()}', '{ProductId}', '{WhId}', NULL, -3000, 12895, 0, 3, 1,
                    '{InvoiceB}', '2026-09-04T10:00:00', '2026-09-04T10:00:00');
            INSERT INTO DocumentSequences (DocType, LastNumber) VALUES (1, 2);
            """);
    }

    private static AlabedDbContext OpenCurrent(SqliteConnection conn) =>
        new(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);

    /// <summary>Legacy-formula COGS: CostAmount when stamped, else snapped unit x qty - the ReportsService formula.</summary>
    private static long LegacyCogs(IEnumerable<StockMovement> ms) => ms
        .Where(m => m.MovementType == StockMovementType.SaleIssue)
        .Sum(m => -(m.CostAmount?.Piastres ?? (long)Math.Round(
            m.BaseQuantity.Thousandths * (decimal)m.UnitCost!.Value.Piastres / 1000m, 0, MidpointRounding.AwayFromZero)));

    [Fact]
    public async Task V14_pool_with_legacy_drift_upgrades_keeps_drift_frozen_and_trades_exactly()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await ExecAsync(conn, V14Script);
        await SeedV14WithDriftAsync(conn);
        await using var ctx = OpenCurrent(conn);

        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        SchemaUpgrades.CurrentSchemaVersion.ShouldBe(21, "current ladder top is step21 (transfer line index, stage 10.1 fix); the schema15 conservation contract asserted below is unchanged");
        // PO-60 column landed idempotently on the upgraded database.
        await using (var cmd = ctx.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PurchaseReturns') WHERE name='ValuationVariance'";
            if (ctx.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
                await ctx.Database.OpenConnectionAsync();
            Convert.ToInt64(await cmd.ExecuteScalarAsync()).ShouldBe(1, "14->15 adds PurchaseReturns.ValuationVariance");
        }

        // Old rows untouched: NULL stamps, legacy replay path, sole-line issues backfilled.
        var stock = new StockRepository(ctx);
        var moves = await stock.GetMovementsAsync(ProductId, WhId);
        moves.Count(m => m.MovementType == StockMovementType.SaleIssue).ShouldBe(2);
        moves.Where(m => m.MovementType == StockMovementType.SaleIssue)
            .ShouldAllBe(m => m.CostAmount == null, "no rewriting of old rows");
        moves.Single(m => m.SourceDocId == InvoiceA).SourceLineId.ShouldBe(LineA, "sole-line legacy issue is backfilled");
        moves.Single(m => m.SourceDocId == InvoiceB).SourceLineId.ShouldBe(LineB, "sole-line legacy issue is backfilled");

        var pos = StockLedger.Replay(moves);
        pos.QuantityOnHand.Thousandths.ShouldBe(16000);
        pos.StockValue.Piastres.ShouldBe(206316, "legacy average path: 250000 - 5000 - round(3000x245000/19000)");
        const long E = 250000;
        var cogs0 = LegacyCogs(moves); // 5000 + 38685 = 43685
        cogs0.ShouldBe(43685);
        (pos.StockValue.Piastres + cogs0 - E).ShouldBe(1, "the historical drift D=+1 is present before any new trade");

        // New trade after the upgrade: stamped exactly from the legacy pool.
        ICatalogRepository cat = new CatalogRepository(ctx);
        ISettingsRepository set = new SettingsRepository(ctx);
        IUnitOfWork uow = new UnitOfWork(ctx);
        var seq = new DocumentSequenceRepository(ctx);
        IStockRepository stock2 = new StockRepository(ctx);
        await new SettingsService(set, uow).SetTrackInventoryAsync(true);
        var sales = new SalesInvoiceService(new SalesInvoiceRepository(ctx), new PurchaseInvoiceRepository(ctx),
            cat, stock2, seq, new PartyPaymentRepository(ctx), set, uow,
            new FixedClock(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)));
        var s1 = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 30), CustomerId, null, WhId, null, null,
            [new InvoiceLineInput(ProductId, ProductUnitId, 1m, 300m)]));
        await sales.PostAsync(s1, new PostSalesOptions());
        ctx.ChangeTracker.Clear();

        var moves2 = await stock.GetMovementsAsync(ProductId, WhId);
        var newIssue = moves2.Single(m => m.SourceDocId == s1);
        newIssue.CostAmount.ShouldNotBeNull("new outflows are stamped after the upgrade");
        newIssue.SourceLineId.ShouldNotBeNull();
        // pool 16 / 206316 -> stamp round(1000 x 206316 / 16000) = 12895 (single rounding)
        newIssue.CostAmount!.Value.Piastres.ShouldBe(-12895);
        var pos2 = StockLedger.Replay(moves2);
        pos2.QuantityOnHand.Thousandths.ShouldBe(15000);
        pos2.StockValue.Piastres.ShouldBe(206316 - 12895);
        (pos2.StockValue.Piastres + LegacyCogs(moves2) - E).ShouldBe(1,
            "D stays FROZEN at +1: new exact stamping neither grows nor repairs the historical drift");

        // Full draw closes the pool at exactly 0/0 with D still frozen.
        var s2 = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 30), CustomerId, null, WhId, null, null,
            [new InvoiceLineInput(ProductId, ProductUnitId, 15m, 300m)]));
        await sales.PostAsync(s2, new PostSalesOptions());
        ctx.ChangeTracker.Clear();
        var moves3 = await stock.GetMovementsAsync(ProductId, WhId);
        moves3.Single(m => m.SourceDocId == s2).CostAmount!.Value.Piastres.ShouldBe(-(206316 - 12895),
            "a full draw takes the exact remainder");
        var pos3 = StockLedger.Replay(moves3);
        pos3.QuantityOnHand.Thousandths.ShouldBe(0);
        pos3.StockValue.Piastres.ShouldBe(0);
        (pos3.StockValue.Piastres + LegacyCogs(moves3) - E).ShouldBe(1,
            "the pool closes exactly; D=+1 remains as the frozen historical record");

        // Numbering continued from the old sequence.
        var n1 = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(s1);
        n1!.Number.ShouldBe("3");
    }
}
