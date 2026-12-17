using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Returns;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v25 PO decision: the header-discount apportionment of v24 mirrored to purchase returns - the
/// supplier is debited only what we actually owed for the returned units. Same fixture shape as
/// the sales side: 3 x 3.33 @ 33% (line total 669) + 1 x 0.01 (line total 1), 10% header
/// discount -> subtotal 670, discount 67 (line1 share 67), goods net 603. Supplier balances are
/// negative while we owe.
/// </summary>
public class PurchaseReturnDiscountApportionmentTests
{
    private sealed class Fixture : IAsyncLifetime
    {
        public SqliteConnection Conn = null!;
        public AlabedDbContext C = null!;
        public PurchaseReturnService RetSvc = null!;
        public IPurchaseReturnRepository Rets = null!;
        public PartyLedgerService Ledger = null!;
        public FixedClock Clock = null!;
        public Guid Supplier, InvoiceId, WarehouseId;
        public PurchaseInvoiceLine Line1 = null!, Line2 = null!;

        public async Task InitializeAsync()
        {
            Conn = new SqliteConnection("Data Source=:memory:");
            await Conn.OpenAsync();
            C = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(Conn).Options);
            await C.Database.EnsureCreatedAsync();
            Clock = new FixedClock(new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc));
            ICatalogRepository cat = new CatalogRepository(C); ISettingsRepository set = new SettingsRepository(C);
            IUnitOfWork uow = new UnitOfWork(C); var seq = new DocumentSequenceRepository(C);
            var sales = new SalesInvoiceRepository(C); var pur = new PurchaseInvoiceRepository(C);
            var pays = new PartyPaymentRepository(C); var stock = new StockRepository(C);
            Rets = new PurchaseReturnRepository(C);
            var catalog = new CatalogService(cat, uow);
            var purchaseSvc = new PurchaseInvoiceService(pur, cat, stock, seq, set, uow, Clock);
            RetSvc = new PurchaseReturnService(Rets, pur, cat, stock, seq, pays, set, uow, Clock);
            Ledger = new PartyLedgerService(cat, sales, pur, pays, purchaseReturns: Rets);

            var unit = await catalog.CreateUnitAsync("قطعة");
            Supplier = await catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
            WarehouseId = await TestStock.SeedAsync(C, prod);
            var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

            InvoiceId = await purchaseSvc.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                Clock.Today, Supplier, null, WarehouseId, null, null,
                [
                    new InvoiceLineInput(prod, pu, 3m, 3.33m, DiscountKind.Percentage, 33m),
                    new InvoiceLineInput(prod, pu, 1m, 0.01m),
                ],
                InvoiceDiscountKind: DiscountKind.Percentage, InvoiceDiscountValue: 10m));
            await purchaseSvc.PostAsync(InvoiceId);
            var invoice = (await pur.GetWithLinesAsync(InvoiceId))!;
            invoice.Total.Piastres.ShouldBe(603);
            Line1 = invoice.Lines.Single(l => l.Quantity.ToUnits() == 3m);
            Line2 = invoice.Lines.Single(l => l.Quantity.ToUnits() == 1m);
        }

        public async Task<Domain.Entities.Returns.PurchaseReturn> ReturnAsync(
            params (Guid SourceLineId, decimal Qty)[] lines)
        {
            var id = await RetSvc.CreateDraftAsync(new CreatePurchaseReturnInput(
                Clock.Today, Supplier, null, InvoiceId, null,
                lines.Select(l =>
                {
                    var src = l.SourceLineId == Line1.Id ? Line1 : Line2;
                    return new SalesReturnLineInput(l.SourceLineId, src.ProductId, src.ProductUnitId, l.Qty, null);
                }).ToList()));
            await RetSvc.PostAsync(id, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
            return (await Rets.GetWithLinesAsync(id))!;
        }

        public Task DisposeAsync() { C.Dispose(); Conn.Dispose(); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Partial_purchase_return_nets_the_apportioned_header_discount_share()
    {
        var f = new Fixture(); await f.InitializeAsync();
        try
        {
            var ret = await f.ReturnAsync((f.Line1.Id, 1m));
            var line = ret.Lines.Single();
            line.LineTotal.Piastres.ShouldBe(223);
            line.InvoiceDiscountShare.Piastres.ShouldBe(22);
            ret.Total.Piastres.ShouldBe(201);
            // Supplier balance: owed -603, return debits back 201 -> -402.
            (await f.Ledger.GetBalanceAsync(f.Supplier)).Piastres.ShouldBe(-402);
        }
        finally { await f.DisposeAsync(); }
    }

    [Fact]
    public async Task Multiple_partial_purchase_returns_sum_to_the_invoice_net_exactly()
    {
        var f = new Fixture(); await f.InitializeAsync();
        try
        {
            var r1 = await f.ReturnAsync((f.Line1.Id, 1m));
            var r2 = await f.ReturnAsync((f.Line1.Id, 1m));
            var r3 = await f.ReturnAsync((f.Line1.Id, 1m));
            var r4 = await f.ReturnAsync((f.Line2.Id, 1m));

            r1.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(22);
            r2.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(23);
            r3.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(22);
            r4.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(0);

            new[] { r1, r2, r3, r4 }.Sum(r => r.Total.Piastres).ShouldBe(603);
            (await f.Ledger.GetBalanceAsync(f.Supplier)).Piastres.ShouldBe(0);
        }
        finally { await f.DisposeAsync(); }
    }

    [Fact]
    public async Task Full_purchase_return_debits_the_invoice_net_excluding_other_charges()
    {
        var f = new Fixture(); await f.InitializeAsync();
        try
        {
            var ret = await f.ReturnAsync((f.Line1.Id, 3m), (f.Line2.Id, 1m));
            ret.Subtotal.Piastres.ShouldBe(670);
            ret.Total.Piastres.ShouldBe(603);
            (await f.Ledger.GetBalanceAsync(f.Supplier)).Piastres.ShouldBe(0);
        }
        finally { await f.DisposeAsync(); }
    }
}
