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

/// <summary>Settings setters persist immediately; INV-07 warehouse transfers; TRE-03 treasury transfers.</summary>
public class BeyondBuild1Part3Tests
{
    // ---------- Settings persistence (the WPF workaround bug) ----------

    [Fact]
    public async Task Settings_setter_persists_immediately_visible_from_a_fresh_scope()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();

        await using (var c1 = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options))
        {
            await c1.Database.EnsureCreatedAsync();
            var settings = new SettingsService(new SettingsRepository(c1), new UnitOfWork(c1));
            (await settings.TrackInventoryAsync()).ShouldBeTrue(); // always on since 2026-11-30
            await settings.SetTrackInventoryAsync(true);
            await settings.SetCostingMethodAsync(CostingMethod.LastPurchasePrice);
        }

        // Fresh scope: a new context over the same database must see the values.
        await using (var c2 = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options))
        {
            var settings = new SettingsService(new SettingsRepository(c2), new UnitOfWork(c2));
            (await settings.TrackInventoryAsync()).ShouldBeTrue();
            (await settings.CostingMethodAsync()).ShouldBe(CostingMethod.LastPurchasePrice);
        }

        await conn.DisposeAsync();
    }

    [Fact]
    public async Task Read_only_settings_service_throws_on_write_instead_of_staging_silently()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var c = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();

        var readOnly = new SettingsService(new SettingsRepository(c));
        await Should.ThrowAsync<InvalidOperationException>(() => readOnly.SetCostingMethodAsync(CostingMethod.LastPurchasePrice));
    }

    // ---------- shared env ----------

    private sealed record Env(
        AlabedDbContext Ctx, CatalogService Catalog, SalesInvoiceService Sales,
        PurchaseInvoiceService Purchase, PaymentService Payments, ReportsService Reports,
        WarehouseTransferService Transfers, TreasuryTransferService TreasuryTransfers,
        TreasuryJournalService Treasury, InventoryService Inventory,
        Guid Warehouse, Guid Warehouse2, Guid Unit, Guid Customer, Guid Supplier,
        Guid Product, Guid ProductUnit, Guid Cash, Guid Bank, FixedClock Clock);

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
        var expRepo = new ExpenseRepository(c); var chqRepo = new ChequeRepository(c);
        var incRepo = new IncomeVoucherRepository(c); var trRepo = new TreasuryTransferRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(true);
        var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, clock);
        var purSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, clock);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);
        var treasury = new TreasuryJournalService(pays, expRepo, incRepo, trRepo);
        var reports = new ReportsService(cat, sales, pur, pays, expRepo, chqRepo, stock,
            new PartyLedgerService(cat, sales, pur, pays), incRepo, trRepo);
        var transfers = new WarehouseTransferService(
            new StockTransferRepository(c), stock, cat, set, seq, uow, clock);
        var treasuryTransfers = new TreasuryTransferService(trRepo, cat, seq, uow, clock);
        var inventory = new InventoryService(stock, set);

        var wh = await catalog.CreateWarehouseAsync("الرئيسي");
        var wh2 = await catalog.CreateWarehouseAsync("الفرع");
        var unit = await catalog.CreateUnitAsync("قطعة");
        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
        var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;
        var cash = await catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var bank = await catalog.CreatePaymentMethodAsync("بنك", isCash: false);

        return new Env(c, catalog, salesSvc, purSvc, paySvc, reports, transfers, treasuryTransfers,
            treasury, inventory, wh, wh2, unit, customer, supplier, prod, pu, cash, bank, clock);
    }

    private static async Task BuyAsync(Env e, Guid warehouse, decimal qty, decimal cost)
    {
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 1), e.Supplier, null, warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
        await e.Purchase.PostAsync(id);
    }

    // ---------- INV-07: warehouse transfer ----------

    [Fact]
    public async Task Warehouse_transfer_moves_stock_and_cost_between_warehouses_T_INV_07()
    {
        var e = await CreateAsync();
        await BuyAsync(e, e.Warehouse, 10m, 5m);

        var transferId = await e.Transfers.TransferAsync(
            new DateOnly(2026, 11, 10), e.Warehouse, e.Warehouse2,
            [new StockTransferLineInput(e.Product, 4m)], "توريد الفرع");

        var source = await e.Inventory.GetPositionAsync(e.Product, e.Warehouse);
        var dest = await e.Inventory.GetPositionAsync(e.Product, e.Warehouse2);
        source.QuantityOnHand.Thousandths.ShouldBe(6000);
        dest.QuantityOnHand.Thousandths.ShouldBe(4000);
        dest.AverageCost.ShouldBe(Money.FromPounds(5m)); // moves at the source's average

        var movements = await e.Reports.GetItemMovementsAsync(e.Product);
        movements.Count.ShouldBe(3);
        // The two legs share a timestamp, so assert the set rather than their relative order.
        var legs = movements.Skip(1).ToList();
        legs.ShouldContain(m => m.MovementType == StockMovementType.TransferOut && m.WarehouseId == e.Warehouse);
        legs.ShouldContain(m => m.MovementType == StockMovementType.TransferIn && m.WarehouseId == e.Warehouse2);
        legs.ShouldAllBe(m => m.SourceDocType == DocumentKind.StockTransfer && m.SourceDocId == transferId);

        var sourceRows = await e.Reports.GetItemMovementsAsync(e.Product, e.Warehouse);
        sourceRows[^1].RunningOnHand.Thousandths.ShouldBe(6000);
        var destRows = await e.Reports.GetItemMovementsAsync(e.Product, e.Warehouse2);
        destRows[^1].RunningOnHand.Thousandths.ShouldBe(4000);

        var stored = await e.Transfers.GetWithLinesAsync(transferId);
        stored!.Number.ShouldBe("1");
        stored.Lines.Single().BaseQuantity.Thousandths.ShouldBe(4000);
    }

    [Fact]
    public async Task Warehouse_transfer_refuses_insufficient_stock_without_consuming_a_number()
    {
        var e = await CreateAsync();
        await BuyAsync(e, e.Warehouse, 3m, 5m);

        var ex = await Should.ThrowAsync<DomainException>(() => e.Transfers.TransferAsync(
            new DateOnly(2026, 11, 10), e.Warehouse, e.Warehouse2,
            [new StockTransferLineInput(e.Product, 4m)]));
        ex.Message.ShouldContain("الرصيد المتاح");

        var okId = await e.Transfers.TransferAsync(
            new DateOnly(2026, 11, 10), e.Warehouse, e.Warehouse2,
            [new StockTransferLineInput(e.Product, 2m)]);
        (await e.Transfers.GetWithLinesAsync(okId))!.Number.ShouldBe("1"); // refusal consumed nothing
    }

    [Fact]
    public async Task Warehouse_transfer_requires_distinct_warehouses()
    {
        var e = await CreateAsync();
        await Should.ThrowAsync<DomainException>(() => e.Transfers.TransferAsync(
            new DateOnly(2026, 11, 10), e.Warehouse, e.Warehouse,
            [new StockTransferLineInput(e.Product, 1m)]));
    }

    // ---------- TRE-03/BNK-01: treasury transfer ----------

    [Fact]
    public async Task Treasury_transfer_posts_out_and_in_legs_in_the_journal_T_TRE_03()
    {
        var e = await CreateAsync();
        var today = e.Clock.Today;
        await e.Payments.CreateAsync(today, e.Customer, PaymentDirection.Receipt, 500m, e.Cash, []);

        await e.TreasuryTransfers.TransferAsync(today, e.Cash, e.Bank, 200m, "إيداع البنك");

        var cashJournal = await e.Treasury.GetJournalAsync(e.Cash);
        cashJournal.ShouldContain(r => r.Description == "تحويل صادر" && r.AmountOut.Piastres == 20000);
        (await e.Treasury.GetBalanceAsync(e.Cash)).Piastres.ShouldBe(30000);

        var bankJournal = await e.Treasury.GetJournalAsync(e.Bank);
        bankJournal.ShouldContain(r => r.Description == "تحويل وارد" && r.AmountIn.Piastres == 20000);
        (await e.Treasury.GetBalanceAsync(e.Bank)).Piastres.ShouldBe(20000);

        var daily = await e.Reports.GetDailyTreasurySummaryAsync(today);
        var cashRow = daily.Single(r => r.MethodId == e.Cash);
        cashRow.TransferOut.Piastres.ShouldBe(20000);
        cashRow.Net.Piastres.ShouldBe(30000);
        var bankRow = daily.Single(r => r.MethodId == e.Bank);
        bankRow.TransferIn.Piastres.ShouldBe(20000);
        bankRow.Net.Piastres.ShouldBe(20000);
    }

    [Fact]
    public async Task Treasury_transfer_refuses_same_method_and_zero_amount()
    {
        var e = await CreateAsync();
        await Should.ThrowAsync<DomainException>(() =>
            e.TreasuryTransfers.TransferAsync(e.Clock.Today, e.Cash, e.Cash, 100m));
        await Should.ThrowAsync<DomainException>(() =>
            e.TreasuryTransfers.TransferAsync(e.Clock.Today, e.Cash, e.Bank, 0m));
        (await e.TreasuryTransfers.ListAsync()).ShouldBeEmpty();
    }
}
