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
/// Schema v12: documents carry a time of day with their date, stored UTC. The UI sends and
/// receives local wall-clock times; old rows backfill from CreatedAt. Runs under the machine's
/// local timezone (UTC in CI), so local == UTC here and the assertions hold either way.
/// </summary>
public class TimeOfDayTests
{
    private sealed class Env : IAsyncDisposable
    {
        public SqliteConnection Conn = new("Data Source=:memory:");
        public AlabedDbContext Ctx = null!;
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public PaymentService Payments = null!;
        public ICatalogRepository Cat = null!;
        public Guid Product, ProductUnitRow, Warehouse, Customer, CashMethod;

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
            e.Payments = new PaymentService(pay, sales, pur, seq, uow, clock);
            var baseUnit = await e.Catalog.CreateUnitAsync("قطعة");
            e.Warehouse = await e.Catalog.CreateWarehouseAsync("الرئيسي");
            e.Customer = await e.Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            e.CashMethod = await e.Catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
            e.Product = await e.Catalog.CreateProductAsync("P1", "بلية", baseUnit);
            await TestStock.SeedAsync(c, e.Product);
            e.ProductUnitRow = (await e.Cat.GetProductWithUnitsAsync(e.Product))!.Units.Single().Id;
            return e;
        }

        public async ValueTask DisposeAsync() { await Ctx.DisposeAsync(); await Conn.DisposeAsync(); }
    }

    private static CreateSalesInvoiceInput Input(Env e, TimeOnly? time) => new(
        new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
        [new InvoiceLineInput(e.Product, e.ProductUnitRow, 1m, 10m)], Time: time);

    [Fact]
    public async Task Invoice_time_round_trips_through_draft_list_history_and_draft_update()
    {
        await using var e = await Env.CreateAsync();

        // Create with an explicit local time.
        var id = await e.Sales.CreateDraftAsync(Input(e, new TimeOnly(14, 30)));
        var draft = await e.Sales.GetDraftAsync(id);
        draft.TimeUtc.ShouldBe(DocumentTime.ToUtc(new DateOnly(2026, 11, 29), new TimeOnly(14, 30), DateTime.UtcNow));
        (await e.Sales.ListDraftsAsync()).Single().Time.ShouldBe(new TimeOnly(14, 30));

        // Draft update with a new time persists it.
        await e.Sales.UpdateDraftAsync(id, Input(e, new TimeOnly(9, 15)));
        (await e.Sales.GetDraftAsync(id)).TimeUtc.ShouldBe(
            DocumentTime.ToUtc(new DateOnly(2026, 11, 29), new TimeOnly(9, 15), DateTime.UtcNow));

        // Posting keeps the document time; the history row shows it.
        await e.Sales.PostAsync(id, new PostSalesOptions());
        (await e.Sales.ListInvoiceHistoryAsync()).Single().Time.ShouldBe(new TimeOnly(9, 15));
    }

    [Fact]
    public async Task Null_time_defaults_to_now_and_voucher_carries_its_own_time()
    {
        await using var e = await Env.CreateAsync();

        var id = await e.Sales.CreateDraftAsync(Input(e, null));
        // Null time defaults to the business-zone (Africa/Cairo) wall-clock now (FixedClock says 10:00 UTC).
        (await e.Sales.GetDraftAsync(id)).TimeUtc.ShouldBe(TimeOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"))));

        var pid = await e.Payments.CreateAsync(
            new DateOnly(2026, 11, 29), e.Customer, PaymentDirection.Receipt, 50m, e.CashMethod, [],
            time: new TimeOnly(16, 45));
        var row = (await e.Payments.ListVouchersAsync()).Single();
        row.Time.ShouldBe(new TimeOnly(16, 45));
    }

    [Fact]
    public async Task V14_rows_backfill_time_from_created_at_on_upgrade_to_v12()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "schema-v1.4.sql"));
        await Exec(conn, script);
        await Exec(conn, """
            INSERT INTO Parties (Id, Code, Name, Type, Phone, Address, CreditLimit, DefaultPriceListId, IsActive)
                VALUES ('11111111-1111-1111-1111-111111111111', 'C1', 'عادل', 1, NULL, NULL, NULL, NULL, 1);
            INSERT INTO SalesInvoices (Id, Number, Date, DueDate, CustomerId, PriceListId, WarehouseId,
                    Subtotal, DiscountKind, DiscountValue, DiscountAmount, Total, PaidAmount,
                    PaymentStatus, Status, Notes, ReceivedAmount, CreatedAt, PostedAt, VoidedAt, VoidReason)
                VALUES ('22222222-2222-2222-2222-222222222222', '1', '2026-09-15', NULL,
                    '11111111-1111-1111-1111-111111111111', NULL, NULL,
                    1000, 0, 0, 0, 1000, 0, 1, 2, NULL, NULL, '2026-09-15 10:00:00', '2026-09-15 10:00:00', NULL, NULL);
            INSERT INTO PaymentMethods (Id, Name, IsActive) VALUES ('33333333-3333-3333-3333-333333333333', 'نقدي', 1);
            INSERT INTO PartyPayments (Id, Number, Date, PartyId, Direction, Amount, PaymentMethodId,
                    Notes, Status, CreatedAt, VoidedAt, VoidReason)
                VALUES ('44444444-4444-4444-4444-444444444444', '7', '2026-09-16',
                    '11111111-1111-1111-1111-111111111111', 1, 1000, '33333333-3333-3333-3333-333333333333',
                    NULL, 2, '2026-09-16 18:45:00', NULL, NULL);
            """);

        await using var ctx = new AlabedDbContext(
            new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        (await SchemaUpgrades.UpgradeToCurrentAsync(ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        SchemaUpgrades.CurrentSchemaVersion.ShouldBeGreaterThanOrEqualTo(13);

        // Backfill converts the UTC CreatedAt once to wall clock: expected value follows the machine zone.
        static TimeOnly LocalOf(string utc) => TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(DateTime.Parse(utc), DateTimeKind.Utc), TimeZoneInfo.Local));
        var inv = await new SalesInvoiceRepository(ctx).GetWithLinesAsync(
            Guid.Parse("22222222-2222-2222-2222-222222222222"));
        inv!.TimeUtc.ShouldBe(LocalOf("2026-09-15 10:00:00"));
        var voucher = await ctx.Set<Alabed.Domain.Entities.Payments.PartyPayment>().SingleAsync();
        voucher.TimeUtc.ShouldBe(LocalOf("2026-09-16 18:45:00"));
    }

    private static async Task Exec(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
