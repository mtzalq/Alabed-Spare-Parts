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
/// v27 input hardening: boundary/fuzz sweep over every public Application service entry point
/// that takes numbers or text. The contract: invalid input gets a clean Arabic DomainException;
/// NEVER another exception type (OverflowException, DbUpdateException, ArgumentException...),
/// never a half-saved row, and a refused post consumes no document number (PO-04).
/// </summary>
public class FuzzInputTests
{
    private sealed class Rig : IDisposable
    {
        public readonly SqliteConnection Conn;
        public readonly AlabedDbContext Ctx;
        public readonly FixedClock Clock = new(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc));
        public readonly CatalogService Catalog;
        public readonly SalesInvoiceService Sales;
        public readonly PurchaseInvoiceService Purchases;
        public readonly SalesReturnService SalesReturns;
        public readonly PaymentService Payments;
        public readonly ChequeService Cheques;
        public readonly ExpenseService Expenses;
        public readonly IncomeVoucherService Incomes;
        public readonly TreasuryTransferService TreasuryTransfers;
        public readonly WarehouseTransferService WarehouseTransfers;
        public readonly StockCountService StockCounts;
        public readonly InstallmentService Installments;
        public readonly Guid Unit, Wh, Cash, Bank, Customer, Supplier, Product, ProductUnit, ExpenseCategory;

        public Rig()
        {
            Conn = new SqliteConnection("Data Source=:memory:");
            Conn.Open();
            Ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(Conn).Options);
            Ctx.Database.EnsureCreated();

            ICatalogRepository cat = new CatalogRepository(Ctx);
            ISettingsRepository set = new SettingsRepository(Ctx);
            IUnitOfWork uow = new UnitOfWork(Ctx);
            var seq = new DocumentSequenceRepository(Ctx);
            var sales = new SalesInvoiceRepository(Ctx);
            var pur = new PurchaseInvoiceRepository(Ctx);
            var pays = new PartyPaymentRepository(Ctx);
            var stock = new StockRepository(Ctx);
            var srets = new SalesReturnRepository(Ctx);
            var prets = new PurchaseReturnRepository(Ctx);
            var expenseCats = new ExpenseCategoryRepository(Ctx);
            var counts = new StockCountRepository(Ctx);
            var installments = new InstallmentRepository(Ctx);

            Catalog = new CatalogService(cat, uow);
            var settings = new SettingsService(set, uow);
            settings.SetTrackInventoryAsync(true).GetAwaiter().GetResult();
            Sales = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, Clock, salesReturns: srets);
            Purchases = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, Clock, purchaseReturns: prets);
            SalesReturns = new SalesReturnService(srets, sales, cat, stock, seq, pays, set, uow, Clock);
            Payments = new PaymentService(pays, sales, pur, seq, uow, Clock, salesReturns: srets, purchaseReturns: prets);
            Cheques = new ChequeService(new ChequeRepository(Ctx), cat, Payments, uow, Clock);
            Expenses = new ExpenseService(new ExpenseRepository(Ctx), expenseCats, cat, seq, uow, Clock);
            Incomes = new IncomeVoucherService(new IncomeVoucherRepository(Ctx), expenseCats, cat, seq, uow, Clock);
            TreasuryTransfers = new TreasuryTransferService(new TreasuryTransferRepository(Ctx), cat, seq, uow, Clock);
            WarehouseTransfers = new WarehouseTransferService(
                new StockTransferRepository(Ctx), stock, cat, set, seq, uow, Clock);
            StockCounts = new StockCountService(counts, stock, seq, uow, Clock);
            Installments = new InstallmentService(installments, sales, uow);

            Unit = Catalog.CreateUnitAsync("قطعة").GetAwaiter().GetResult();
            Wh = Catalog.CreateWarehouseAsync("الرئيسي").GetAwaiter().GetResult();
            Cash = Catalog.CreatePaymentMethodAsync("نقدي").GetAwaiter().GetResult();
            Bank = Catalog.CreatePaymentMethodAsync("بنك", isCash: false).GetAwaiter().GetResult();
            Customer = Catalog.CreatePartyAsync("C1", "عادل", PartyType.Customer).GetAwaiter().GetResult();
            Supplier = Catalog.CreatePartyAsync("S1", "المورد", PartyType.Supplier).GetAwaiter().GetResult();
            Product = Catalog.CreateProductAsync("P-A", "بلية", Unit).GetAwaiter().GetResult();
            ProductUnit = Ctx.Set<Alabed.Domain.Entities.Products.ProductUnit>()
                .Single(u => u.ProductId == Product).Id;
            ExpenseCategory = Expenses.AddCategoryAsync("إيجار").GetAwaiter().GetResult();
            stock.AddMovementAsync(new Alabed.Domain.Entities.Stock.StockMovement(
                Product, Wh, null, Quantity.FromUnits(1000m), Money.FromPiastres(150),
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, Product,
                Clock.UtcNow, Clock.UtcNow)).GetAwaiter().GetResult();
        }

        public int PostedSalesCount() => Ctx.SalesInvoices.Count(i => i.Status == DocumentStatus.Posted);
        public int MovementCount() => Ctx.StockMovements.Count();
        public int PaymentCount() => Ctx.PartyPayments.Count();
        public int ExpenseCount() => Ctx.Expenses.Count();
        public int IncomeCount() => Ctx.IncomeVouchers.Count();
        public int ChequeCount() => Ctx.Cheques.Count();

        public CreateSalesInvoiceInput SaleInput(decimal qty, decimal price,
            DiscountKind lineDiscountKind = DiscountKind.None, decimal lineDiscountValue = 0m,
            DiscountKind headerKind = DiscountKind.None, decimal headerValue = 0m, string? notes = null) =>
            new(Clock.Today, Customer, null, Wh, null, notes,
                [new InvoiceLineInput(Product, ProductUnit, qty, price, lineDiscountKind, lineDiscountValue)],
                headerKind, headerValue);

        public void Dispose()
        {
            Ctx.Dispose();
            Conn.Dispose();
        }
    }

    private const string RtlMarked = "قطعة \u202Bابتدائي\u202C"; // RLE/PDF directional marks
    private const string ZeroWidth = "قطعة\u200B"; // zero-width space inside
    private static readonly string InvisibleOnly = "\u200B\u200C\uFEFF"; // zero-width chars + BOM
    private static readonly string TenThousandChars = new('ا', 10_000);

    // ---------- catalog text ----------

    [Fact]
    public async Task Catalog_names_refuse_empty_whitespace_invisible_only_and_huge()
    {
        using var rig = new Rig();
        foreach (var bad in new[] { "", "   ", "\t\n", InvisibleOnly, TenThousandChars })
        {
            var before = rig.Ctx.Units.Count();
            await Should.ThrowAsync<DomainException>(rig.Catalog.CreateUnitAsync(bad));
            rig.Ctx.Units.Count().ShouldBe(before, $"no unit saved for input of length {bad.Length}");
        }
    }

    [Fact]
    public async Task Catalog_names_accept_arabic_with_rtl_marks_and_zero_width_chars()
    {
        using var rig = new Rig();
        var u1 = await rig.Catalog.CreateUnitAsync(RtlMarked);
        var u2 = await rig.Catalog.CreateUnitAsync(ZeroWidth);
        (await rig.Ctx.Units.FindAsync(u1))!.Name.ShouldBe(RtlMarked.Trim());
        (await rig.Ctx.Units.FindAsync(u2))!.Name.ShouldBe(ZeroWidth.Trim());
    }

    [Fact]
    public async Task Duplicate_unit_name_and_party_code_are_clean_refusals()
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreateUnitAsync("قطعة"));
        await Should.ThrowAsync<DomainException>(
            rig.Catalog.CreatePartyAsync("C1", "غيره", PartyType.Customer));
        // Expense categories are idempotent by design (AddCategoryAsync returns the existing one).
        (await rig.Expenses.AddCategoryAsync("إيجار")).ShouldBe(rig.ExpenseCategory);
    }

    [Fact]
    public async Task Party_and_warehouse_names_refuse_empty_and_huge()
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreatePartyAsync("C2", "", PartyType.Customer));
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreatePartyAsync("C2", "   ", PartyType.Customer));
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreatePartyAsync("C2", TenThousandChars, PartyType.Customer));
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreateWarehouseAsync(""));
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreateWarehouseAsync(TenThousandChars));
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreatePaymentMethodAsync(""));
        await Should.ThrowAsync<DomainException>(rig.Catalog.CreatePaymentMethodAsync(TenThousandChars));
    }

    // ---------- money amounts ----------

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-0.5)]
    [InlineData(0.001)] // rounds to zero piastres: a payment of nothing
    public async Task Payment_amounts_refuse_zero_negative_and_nothing(decimal amount)
    {
        using var rig = new Rig();
        var before = rig.PaymentCount();
        await Should.ThrowAsync<DomainException>(rig.Payments.CreateAsync(
            rig.Clock.Today, rig.Customer, PaymentDirection.Receipt, amount, rig.Cash, []));
        rig.PaymentCount().ShouldBe(before);
    }

    [Theory]
    [InlineData(1E15)]
    [InlineData(1E18)]
    public async Task Payment_amounts_refuse_huge_values_without_overflow(decimal amount)
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(rig.Payments.CreateAsync(
            rig.Clock.Today, rig.Customer, PaymentDirection.Receipt, amount, rig.Cash, []));
        rig.PaymentCount().ShouldBe(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(1E15)]
    public async Task Cheque_expense_income_and_transfer_amounts_follow_the_same_contract(decimal amount)
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(rig.Cheques.RecordAsync(
            ChequeDirection.Incoming, rig.Customer, "CH-1", "بنك مصر", rig.Clock.Today.AddDays(7), amount));
        await Should.ThrowAsync<DomainException>(rig.Expenses.RecordAsync(
            rig.Clock.Today, rig.ExpenseCategory, amount, rig.Cash));
        await Should.ThrowAsync<DomainException>(rig.Incomes.RecordAsync(
            rig.Clock.Today, rig.ExpenseCategory, amount, rig.Cash));
        await Should.ThrowAsync<DomainException>(rig.TreasuryTransfers.TransferAsync(
            rig.Clock.Today, rig.Cash, rig.Bank, amount));
        rig.ChequeCount().ShouldBe(0);
        rig.ExpenseCount().ShouldBe(0);
        rig.IncomeCount().ShouldBe(0);
    }

    [Fact]
    public async Task Cheque_text_fields_refuse_empty_and_huge()
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(rig.Cheques.RecordAsync(
            ChequeDirection.Incoming, rig.Customer, "", "بنك مصر", rig.Clock.Today.AddDays(7), 10m));
        await Should.ThrowAsync<DomainException>(rig.Cheques.RecordAsync(
            ChequeDirection.Incoming, rig.Customer, "   ", "بنك مصر", rig.Clock.Today.AddDays(7), 10m));
        await Should.ThrowAsync<DomainException>(rig.Cheques.RecordAsync(
            ChequeDirection.Incoming, rig.Customer, TenThousandChars, "بنك مصر", rig.Clock.Today.AddDays(7), 10m));
        await Should.ThrowAsync<DomainException>(rig.Cheques.RecordAsync(
            ChequeDirection.Incoming, rig.Customer, "CH-1", "", rig.Clock.Today.AddDays(7), 10m));
        rig.ChequeCount().ShouldBe(0);
    }

    // ---------- invoice line quantities and prices ----------

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1E12)]
    [InlineData(0.0001)] // below the thousandth resolution
    public async Task Invoice_line_quantities_refuse_zero_negative_huge_and_sub_resolution(decimal qty)
    {
        using var rig = new Rig();
        var salesBefore = rig.PostedSalesCount(); var movesBefore = rig.MovementCount();
        await Should.ThrowAsync<DomainException>(
            rig.Sales.CreateDraftAsync(rig.SaleInput(qty, 10m)));
        rig.PostedSalesCount().ShouldBe(salesBefore);
        rig.MovementCount().ShouldBe(movesBefore);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-0.01)]
    [InlineData(1E18)]
    public async Task Invoice_line_prices_refuse_negative_and_overflowing(decimal price)
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(
            rig.Sales.CreateDraftAsync(rig.SaleInput(1m, price)));
        rig.PostedSalesCount().ShouldBe(0);
    }

    [Theory]
    [InlineData(101.0)]   // percent over 100
    [InlineData(-5.0)]    // negative percent
    public async Task Invoice_discounts_refuse_nonsense_percentages(decimal percent)
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(
            rig.Sales.CreateDraftAsync(rig.SaleInput(1m, 10m, DiscountKind.Percentage, percent)));
        await Should.ThrowAsync<DomainException>(
            rig.Sales.CreateDraftAsync(rig.SaleInput(1m, 10m, headerKind: DiscountKind.Percentage, headerValue: percent)));
    }

    [Fact]
    public async Task Line_amount_discount_larger_than_the_line_is_a_clean_refusal()
    {
        using var rig = new Rig();
        await Should.ThrowAsync<DomainException>(
            rig.Sales.CreateDraftAsync(rig.SaleInput(1m, 10m, DiscountKind.Amount, 10.01m)));
    }

    [Fact]
    public async Task Document_notes_accept_arabic_rtl_and_refuse_huge()
    {
        using var rig = new Rig();
        var ok = await rig.Sales.CreateDraftAsync(rig.SaleInput(1m, 10m, notes: "ملحوظة \u202Bمهمة\u202C جدا"));
        await rig.Sales.PostAsync(ok, new PostSalesOptions());
        rig.PostedSalesCount().ShouldBe(1);

        await Should.ThrowAsync<DomainException>(
            rig.Sales.CreateDraftAsync(rig.SaleInput(1m, 10m, notes: TenThousandChars)));
        rig.PostedSalesCount().ShouldBe(1);
    }

    // ---------- double calls ----------

    [Fact]
    public async Task Double_post_and_double_void_are_clean_refusals_with_no_state_change()
    {
        using var rig = new Rig();
        var id = await rig.Sales.CreateDraftAsync(rig.SaleInput(2m, 10m));
        await rig.Sales.PostAsync(id, new PostSalesOptions());
        var moves = rig.MovementCount();

        await Should.ThrowAsync<DomainException>(rig.Sales.PostAsync(id, new PostSalesOptions()));
        rig.MovementCount().ShouldBe(moves);

        await rig.Sales.VoidAsync(id, "اختبار");
        var movesAfterVoid = rig.MovementCount();
        await Should.ThrowAsync<DomainException>(rig.Sales.VoidAsync(id, "مرة تانية"));
        rig.MovementCount().ShouldBe(movesAfterVoid);
    }

    // ---------- stock counts and transfers ----------

    [Theory]
    [InlineData(-1)]
    [InlineData(1E12)]
    public async Task Stock_count_quantities_refuse_negative_and_huge(decimal qty)
    {
        using var rig = new Rig();
        var session = await rig.StockCounts.CreateSessionAsync(rig.Clock.Today, rig.Wh);
        await Should.ThrowAsync<DomainException>(rig.StockCounts.SetCountAsync(session, rig.Product, qty));
    }

    [Fact]
    public async Task Warehouse_transfer_refuses_zero_and_negative_line_quantities()
    {
        using var rig = new Rig();
        var wh2 = await rig.Catalog.CreateWarehouseAsync("الفرع");
        await Should.ThrowAsync<DomainException>(rig.WarehouseTransfers.TransferAsync(
            rig.Clock.Today, rig.Wh, wh2, [new StockTransferLineInput(rig.Product, 0m)]));
        await Should.ThrowAsync<DomainException>(rig.WarehouseTransfers.TransferAsync(
            rig.Clock.Today, rig.Wh, wh2, [new StockTransferLineInput(rig.Product, -5m)]));
    }

    // ---------- installments ----------

    [Fact]
    public async Task Installments_refuse_negative_amounts_and_wrong_sums()
    {
        using var rig = new Rig();
        var id = await rig.Sales.CreateDraftAsync(rig.SaleInput(2m, 10m));
        await rig.Sales.PostAsync(id, new PostSalesOptions());

        await Should.ThrowAsync<DomainException>(rig.Installments.SetScheduleAsync(id,
            [new InstallmentInput(rig.Clock.Today.AddDays(30), -20m),
             new InstallmentInput(rig.Clock.Today.AddDays(60), 40m)]));
        await Should.ThrowAsync<DomainException>(rig.Installments.SetScheduleAsync(id,
            [new InstallmentInput(rig.Clock.Today.AddDays(30), 19.99m)]));
    }
}
