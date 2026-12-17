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
/// v24 PO decision: linked returns apportion the source invoice's HEADER discount to the
/// returned quantity (largest-remainder per line, cumulative rounding across partials), so the
/// customer is never credited more than he paid and a full return equals the invoice net.
/// Fixture invoice: 3 x 3.33 @ 33% line discount (line total 669) + 1 x 0.01 (line total 1),
/// 10% header discount -> subtotal 670, discount 67 (line1 share 67, line2 share 0), net 603.
/// </summary>
public class ReturnDiscountApportionmentTests
{
    private sealed class Fixture : IAsyncLifetime
    {
        public SqliteConnection Conn = null!;
        public AlabedDbContext C = null!;
        public SalesReturnService RetSvc = null!;
        public ISalesReturnRepository Rets = null!;
        public PartyLedgerService Ledger = null!;
        public FixedClock Clock = null!;
        public Guid Customer, InvoiceId, WarehouseId;
        public SalesInvoiceLine Line1 = null!, Line2 = null!;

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
            Rets = new SalesReturnRepository(C);
            var catalog = new CatalogService(cat, uow);
            var salesSvc = new SalesInvoiceService(sales, pur, cat, stock, seq, pays, set, uow, Clock);
            RetSvc = new SalesReturnService(Rets, sales, cat, stock, seq, pays, set, uow, Clock);
            Ledger = new PartyLedgerService(cat, sales, pur, pays, salesReturns: Rets);

            var unit = await catalog.CreateUnitAsync("قطعة");
            Customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
            var prod = await catalog.CreateProductAsync("P1", "بلية", unit);
            WarehouseId = await TestStock.SeedAsync(C, prod);
            var pu = (await cat.GetProductWithUnitsAsync(prod))!.Units.First().Id;

            InvoiceId = await salesSvc.CreateDraftAsync(new CreateSalesInvoiceInput(
                Clock.Today, Customer, null, WarehouseId, null, null,
                [
                    new InvoiceLineInput(prod, pu, 3m, 3.33m, DiscountKind.Percentage, 33m),
                    new InvoiceLineInput(prod, pu, 1m, 0.01m),
                ],
                InvoiceDiscountKind: DiscountKind.Percentage, InvoiceDiscountValue: 10m));
            await salesSvc.PostAsync(InvoiceId, new PostSalesOptions());
            var invoice = (await sales.GetWithLinesAsync(InvoiceId))!;
            invoice.Total.Piastres.ShouldBe(603);
            Line1 = invoice.Lines.Single(l => l.Quantity.ToUnits() == 3m);
            Line2 = invoice.Lines.Single(l => l.Quantity.ToUnits() == 1m);
        }

        public async Task<Domain.Entities.Returns.SalesReturn> ReturnAsync(
            params (Guid SourceLineId, decimal Qty)[] lines)
        {
            var id = await RetSvc.CreateDraftAsync(new CreateSalesReturnInput(
                Clock.Today, Customer, null, InvoiceId, null,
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
    public async Task Partial_return_nets_the_apportioned_header_discount_share()
    {
        var f = new Fixture(); await f.InitializeAsync();
        try
        {
            var ret = await f.ReturnAsync((f.Line1.Id, 1m));
            var line = ret.Lines.Single();
            line.LineTotal.Piastres.ShouldBe(223);                       // 3.33 - 33% = 2.23
            line.InvoiceDiscountShare.Piastres.ShouldBe(22);             // round(67 x 1/3) = 22
            ret.Total.Piastres.ShouldBe(201);                            // credited what was paid, not 223
            (await f.Ledger.GetBalanceAsync(f.Customer)).Piastres.ShouldBe(603 - 201);
        }
        finally { await f.DisposeAsync(); }
    }

    [Fact]
    public async Task Multiple_partial_returns_sum_to_the_invoice_net_exactly()
    {
        var f = new Fixture(); await f.InitializeAsync();
        try
        {
            var r1 = await f.ReturnAsync((f.Line1.Id, 1m));
            var r2 = await f.ReturnAsync((f.Line1.Id, 1m));
            var r3 = await f.ReturnAsync((f.Line1.Id, 1m));
            var r4 = await f.ReturnAsync((f.Line2.Id, 1m));

            // Cumulative rounding: 22, 23, 22 -> 67 across the three partials of line 1.
            r1.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(22);
            r2.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(23);
            r3.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(22);
            r4.Lines.Single().InvoiceDiscountShare.Piastres.ShouldBe(0);

            var credited = new[] { r1, r2, r3, r4 }.Sum(r => r.Total.Piastres);
            credited.ShouldBe(603);                                      // == invoice net, not 670
            (await f.Ledger.GetBalanceAsync(f.Customer)).Piastres.ShouldBe(0);
        }
        finally { await f.DisposeAsync(); }
    }

    [Fact]
    public async Task Two_return_lines_on_the_same_source_line_share_one_apportionment()
    {
        var f = new Fixture(); await f.InitializeAsync();
        try
        {
            // One return, two lines against the same source line (1 + 2 units = full quantity).
            var ret = await f.ReturnAsync((f.Line1.Id, 1m), (f.Line1.Id, 2m));
            ret.Lines.Sum(l => l.InvoiceDiscountShare.Piastres).ShouldBe(67);
            ret.Total.Piastres.ShouldBe(669 - 67);
        }
        finally { await f.DisposeAsync(); }
    }
}
