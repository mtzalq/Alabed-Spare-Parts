using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v24 void-chain review: voiding a document that other documents hang off must not corrupt
/// stock or balances. Guards under test: invoice void refuses while posted returns exist
/// (both sales and purchase, both void paths), and a return's refund voucher can only be
/// voided through its return (DEF-93), never directly.
/// </summary>
public class VoidChainTests
{
    private sealed class Fx : IAsyncLifetime
    {
        public SqliteConnection Conn = null!;
        public AlabedDbContext C = null!;
        public FixedClock Clock = null!;
        public CatalogService Catalog = null!;
        public SalesInvoiceService Sales = null!;
        public PurchaseInvoiceService Purchases = null!;
        public SalesReturnService SalesReturns = null!;
        public PurchaseReturnService PurchaseReturns = null!;
        public PaymentService Payments = null!;
        public PartyLedgerService Ledger = null!;
        public TreasuryJournalService Treasury = null!;
        public ICatalogRepository Cat = null!;
        public Guid Unit, Warehouse, Customer, Supplier, Product, Pu, CashMethod;

        public async Task InitializeAsync()
        {
            Conn = new SqliteConnection("Data Source=:memory:");
            await Conn.OpenAsync();
            C = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(Conn).Options);
            await C.Database.EnsureCreatedAsync();
            Clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            Cat = new CatalogRepository(C); ISettingsRepository set = new SettingsRepository(C);
            IUnitOfWork uow = new UnitOfWork(C); var seq = new DocumentSequenceRepository(C);
            var sales = new SalesInvoiceRepository(C); var pur = new PurchaseInvoiceRepository(C);
            var pays = new PartyPaymentRepository(C); var stock = new StockRepository(C);
            var srets = new SalesReturnRepository(C); var prets = new PurchaseReturnRepository(C);
            Catalog = new CatalogService(Cat, uow);
            Sales = new SalesInvoiceService(sales, pur, Cat, stock, seq, pays, set, uow, Clock, salesReturns: srets);
            Purchases = new PurchaseInvoiceService(pur, Cat, stock, seq, set, uow, Clock, purchaseReturns: prets);
            SalesReturns = new SalesReturnService(srets, sales, Cat, stock, seq, pays, set, uow, Clock);
            PurchaseReturns = new PurchaseReturnService(prets, pur, Cat, stock, seq, pays, set, uow, Clock);
            Payments = new PaymentService(pays, sales, pur, seq, uow, Clock,
                salesReturns: srets, purchaseReturns: prets);
            Ledger = new PartyLedgerService(Cat, sales, pur, pays, salesReturns: srets, purchaseReturns: prets);
            Treasury = new TreasuryJournalService(pays, new ExpenseRepository(C));

            await new SettingsService(set, uow).SetTrackInventoryAsync(true);
            Unit = await Catalog.CreateUnitAsync("قطعة");
            Warehouse = await Catalog.CreateWarehouseAsync("الرئيسي");
            Customer = await Catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            Supplier = await Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            Product = await Catalog.CreateProductAsync("P1", "بلية", Unit);
            Pu = (await Cat.GetProductWithUnitsAsync(Product))!.Units.First().Id;
            CashMethod = await Catalog.CreatePaymentMethodAsync("نقدي");
            await stock.AddMovementAsync(new StockMovement(
                Product, Warehouse, null, Quantity.FromUnits(10), Money.FromPiastres(100),
                StockMovementType.OpeningBalance, DocumentKind.OpeningBalance, Product,
                Clock.UtcNow, Clock.UtcNow));
        }

        public Task DisposeAsync() { C.Dispose(); Conn.Dispose(); return Task.CompletedTask; }

        public async Task<long> OnHand()
        {
            var stock = new StockRepository(C);
            var moves = await stock.GetMovementsAsync(Product, Warehouse);
            return StockLedger.Replay(moves).QuantityOnHand.Thousandths;
        }

        public async Task<Guid> Sell(decimal qty)
        {
            var id = await Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
                Clock.Today, Customer, null, Warehouse, null, null,
                [new InvoiceLineInput(Product, Pu, qty, 5.00m)]));
            await Sales.PostAsync(id, new PostSalesOptions());
            return id;
        }

        public async Task<Guid> ReturnSale(Guid invoiceId, decimal qty, PostReturnOptions options)
        {
            var invoice = (await new SalesInvoiceRepository(C).GetWithLinesAsync(invoiceId))!;
            var line = invoice.Lines.Single();
            var id = await SalesReturns.CreateDraftAsync(new CreateSalesReturnInput(
                Clock.Today, Customer, Warehouse, invoiceId, null,
                [new SalesReturnLineInput(line.Id, Product, Pu, qty, null)]));
            await SalesReturns.PostAsync(id, options);
            return id;
        }
    }

    [Fact]
    public async Task Void_sales_invoice_with_posted_return_is_refused_until_the_return_is_voided()
    {
        var f = new Fx(); await f.InitializeAsync();
        try
        {
            var invoiceId = await f.Sell(4m);                       // on hand 10 - 4 = 6
            var returnId = await f.ReturnSale(invoiceId, 1m, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

            var ex = await Should.ThrowAsync<DomainException>(() => f.Sales.VoidAsync(invoiceId, "خطأ"));
            ex.Message.ShouldBe("لا يمكن إلغاء فاتورة عليها مرتجعات مرحلة. الغي المرتجعات الأول.");
            var ex2 = await Should.ThrowAsync<DomainException>(() => f.Sales.VoidInvoiceWithPaymentsAsync(invoiceId, "خطأ"));
            ex2.Message.ShouldBe("لا يمكن إلغاء فاتورة عليها مرتجعات مرحلة. الغي المرتجعات الأول.");

            // Refusal changed nothing: invoice still posted, stock untouched.
            (await f.OnHand()).ShouldBe(7000);

            await f.SalesReturns.VoidAsync(returnId, "تراجع");      // goods leave again: 6
            await f.Sales.VoidAsync(invoiceId, "خطأ");              // now allowed: 6 + 4 = 10
            (await f.OnHand()).ShouldBe(10000);
            (await f.Ledger.GetBalanceAsync(f.Customer)).Piastres.ShouldBe(0);
        }
        finally { await f.DisposeAsync(); }
    }

    [Fact]
    public async Task Void_purchase_invoice_with_posted_purchase_return_is_refused()
    {
        var f = new Fx(); await f.InitializeAsync();
        try
        {
            var buyId = await f.Purchases.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                f.Clock.Today, f.Supplier, null, f.Warehouse, null, null,
                [new InvoiceLineInput(f.Product, f.Pu, 5m, 1.00m)]));
            await f.Purchases.PostAsync(buyId);                     // 10 + 5 = 15

            var buy = (await new PurchaseInvoiceRepository(f.C).GetWithLinesAsync(buyId))!;
            var line = buy.Lines.Single();
            var retId = await f.PurchaseReturns.CreateDraftAsync(new CreatePurchaseReturnInput(
                f.Clock.Today, f.Supplier, f.Warehouse, buyId, null,
                [new SalesReturnLineInput(line.Id, f.Product, f.Pu, 1m, null)]));
            await f.PurchaseReturns.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع")); // 14

            var ex = await Should.ThrowAsync<DomainException>(() => f.Purchases.VoidAsync(buyId, "خطأ"));
            ex.Message.ShouldBe("لا يمكن إلغاء فاتورة شراء عليها مرتجعات مرحلة. الغي المرتجعات الأول.");
            (await f.OnHand()).ShouldBe(14000);

            await f.PurchaseReturns.VoidAsync(retId, "تراجع");      // 15
            await f.Purchases.VoidAsync(buyId, "خطأ");              // 10
            (await f.OnHand()).ShouldBe(10000);
        }
        finally { await f.DisposeAsync(); }
    }

    [Fact]
    public async Task Refund_voucher_of_a_posted_return_cannot_be_voided_directly()
    {
        var f = new Fx(); await f.InitializeAsync();
        try
        {
            var invoiceId = await f.Sell(2m);                       // 1000 piastres
            await f.Payments.CreateAsync(f.Clock.Today, f.Customer, PaymentDirection.Receipt, 10m,
                f.CashMethod, [new AllocationInput(DocumentKind.SalesInvoice, invoiceId, 10m)]);

            var returnId = await f.ReturnSale(invoiceId, 1m,
                new PostReturnOptions(RefundMethod.CashRefund, "مرتجع", PaymentMethodId: f.CashMethod));
            var ret = (await new SalesReturnRepository(f.C).GetWithLinesAsync(returnId))!;
            var voucherId = ret.RefundPaymentId!.Value;
            (await f.Treasury.GetBalanceAsync(f.CashMethod)).Piastres.ShouldBe(500);   // 1000 - 500

            var ex = await Should.ThrowAsync<DomainException>(() => f.Payments.VoidAsync(voucherId, "خطأ"));
            ex.Message.ShouldBe("السند ده رد نقدي لمرتجع بيع مرحل. الغي المرتجع وهو هيلغي السند معاه.");
            (await f.Treasury.GetBalanceAsync(f.CashMethod)).Piastres.ShouldBe(500);   // unchanged

            await f.SalesReturns.VoidAsync(returnId, "تراجع");      // DEF-93: voucher voids with it
            (await f.Treasury.GetBalanceAsync(f.CashMethod)).Piastres.ShouldBe(1000);
        }
        finally { await f.DisposeAsync(); }
    }
}
