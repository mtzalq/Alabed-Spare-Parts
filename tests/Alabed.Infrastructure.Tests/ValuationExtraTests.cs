using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Tester regression for the v37 candidate: mixed-cost receipts, fractional quantities. After every step (sale, edit up,
/// edit down, partial return, return void, invoice void) value bought must equal stock value + COGS (net of returns),
/// exactly: stamped outflows (PO-58) make value bought == stock value + COGS with zero residue. Every step's numbers are kept in the assertion message.
/// </summary>
public class ValuationExtraTests
{

    private sealed class Rig
    {
        public SalesPostingTests.Env E = null!; public SalesInvoiceEditService Edit = null!; public ReportsService Reports = null!;
        public long Bought; public List<string> Log = [];

        public async Task<long> StockValue()
        {
            E.Ctx.ChangeTracker.Clear();
            var inv = new InventoryService(new StockRepository(E.Ctx), new SettingsRepository(E.Ctx));
            return (await inv.GetPositionAsync(E.Product, E.Warehouse)).StockValue.Piastres;
        }
        public async Task<decimal> OnHand()
        {
            E.Ctx.ChangeTracker.Clear();
            var inv = new InventoryService(new StockRepository(E.Ctx), new SettingsRepository(E.Ctx));
            return (await inv.GetPositionAsync(E.Product, E.Warehouse)).QuantityOnHand.ToUnits();
        }
        public async Task<(long Cogs, long ProfitTableCost)> Cogs()
        {
            E.Ctx.ChangeTracker.Clear();
            var inc = await Reports.GetIncomeStatementAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
            var prof = await Reports.GetSalesAndProfitAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
            return (inc.CostOfGoodsSold.Piastres, prof.TotalCost.Piastres);
        }
        public async Task Check(string step, decimal expectedOnHand, bool compareProfitReport = true)
        {
            var sv = await StockValue(); var (cogs, profitCost) = await Cogs(); var oh = await OnHand();
            var diff = Bought - (sv + cogs);
            Log.Add($"{step}: onHand={oh} stockValue={sv} cogs(income)={cogs} cogs(profit)={profitCost} bought={Bought} diff={diff}");
            oh.ShouldBe(expectedOnHand, string.Join("\n", Log));
            diff.ShouldBe(0, "exact conservation, no tolerance\n" + string.Join("\n", Log));
            if (compareProfitReport) cogs.ShouldBe(profitCost, "income-statement COGS and profit-report cost disagree\n" + string.Join("\n", Log));
        }
    }

    private static async Task<Rig> StartAsync()
    {
        var r = new Rig { E = await SalesPostingTests.Env.CreateAsync(trackInventory: true) };
        var e = r.E;
        await PostedDocumentGuards.ApplySqliteAsync(e.Ctx);
        var c = e.Ctx;
        r.Edit = new SalesInvoiceEditService(new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c), new CatalogRepository(c),
            new StockRepository(c), new PartyPaymentRepository(c), new SettingsRepository(c), new UnitOfWork(c),
            new FixedClock(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)), new PostedEditGate(c), new AuditLogRepository(c),
            new SalesReturnRepository(c), new InstallmentRepository(c));
        r.Reports = new ReportsService(new CatalogRepository(c), new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c),
            new PartyPaymentRepository(c), new ExpenseRepository(c), new ChequeRepository(c), new StockRepository(c),
            new PartyLedgerService(new CatalogRepository(c), new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c), new PartyPaymentRepository(c)),
            new IncomeVoucherRepository(c));
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        async Task Buy(decimal qty, decimal cost)
        {
            var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 20), supplier, null, e.Warehouse, null, null,
                [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
            await e.Purchase.PostAsync(p);
            r.Bought += (long)Math.Round(qty * cost * 100m, MidpointRounding.AwayFromZero);
        }
        await Buy(3.333m, 10m);
        await Buy(6.667m, 13m);
        return r;
    }

    [Fact]
    public async Task Mixed_cost_fractional_sale_edit_return_and_voids_keep_stock_value_plus_cogs_equal_to_value_bought()
    {
        var r = await StartAsync(); await using var _e = r.E; var e = r.E;
        await r.Check("after purchases", 10m);

        var sale = await e.Draft(7.001m, 30m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.Single().Id;
        await r.Check("after sale 7.001", 2.999m);

        EditPostedSalesInput Edit(decimal q) => new(new DateOnly(2026, 11, 27), null, e.Customer, null, null, null,
            [new EditPostedLineInput(lineId, e.Product, e.ProductUnit, q, 30m)]);
        var open = await r.Edit.GetPostedForEditAsync(sale);
        await r.Edit.EditPostedAsync(sale, Edit(9.5m), open.Token);
        await r.Check("edit up to 9.5", 0.5m);

        open = await r.Edit.GetPostedForEditAsync(sale);
        await r.Edit.EditPostedAsync(sale, Edit(2.25m), open.Token);
        await r.Check("edit down to 2.25", 7.75m);

        var svc = SalesReturnTests.Service(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 27), e.Customer, null, sale, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 1.125m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب"));
        await r.Check("partial return 1.125", 8.875m, compareProfitReport: false); // profit table is per invoice (gross), income statement nets the return

        await svc.VoidAsync(rid, "غلط");
        await r.Check("return voided", 7.75m);

        await e.Sales.VoidAsync(sale, "غلط");
        await r.Check("invoice voided", 10m);
        var sv = await r.StockValue();
        sv.ShouldBe(r.Bought, "after voiding everything the stock value must be back to what was bought, exactly\n" + string.Join("\n", r.Log));
    }

    [Fact]
    public async Task Edit_reducing_a_line_returns_a_proportional_share_of_the_stamped_layer_and_cogs_follows_exactly()
    {
        var r = await StartAsync(); await using var _e = r.E; var e = r.E;
        var sale = await e.Draft(9m, 30m);                     // takes all 3.333 @10 and 5.667 @13 on any order
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.Single().Id;
        var cogsBefore = (await r.Cogs()).Cogs;
        var open = await r.Edit.GetPostedForEditAsync(sale);
        await r.Edit.EditPostedAsync(sale, new EditPostedSalesInput(new DateOnly(2026, 11, 27), null, e.Customer, null, null, null,
            [new EditPostedLineInput(lineId, e.Product, e.ProductUnit, 4m, 30m)]), open.Token);
        var cogsAfter = (await r.Cogs()).Cogs;
        cogsAfter.ShouldBeLessThan(cogsBefore);
        // never below the cheapest possible cost of 4 units, never above the dearest
        // Sale 9000 thousandths stamped -10800 (pool 10000/12000); reducing to 4000 returns
        // round(10800 x 5000/9000) = 6000, so COGS = 4800 = 4 units at the 1200 pool share, exactly.
        cogsAfter.ShouldBe(4800);
        await r.Check("edit 9 -> 4", 6m);
    }

    [Fact]
    public async Task Interleaved_receipts_then_editing_or_voiding_the_older_sale_keeps_the_invariant()
    {
        // The risky case named by the developer: the older sale was costed at the pool average of its time; a later
        // receipt at another cost changed the pool average before the older sale is edited, returned or voided.
        var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true); await using var _e = e;
        await PostedDocumentGuards.ApplySqliteAsync(e.Ctx);
        var c = e.Ctx;
        var r = new Rig { E = e };
        r.Edit = new SalesInvoiceEditService(new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c), new CatalogRepository(c),
            new StockRepository(c), new PartyPaymentRepository(c), new SettingsRepository(c), new UnitOfWork(c),
            new FixedClock(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)), new PostedEditGate(c), new AuditLogRepository(c),
            new SalesReturnRepository(c), new InstallmentRepository(c));
        r.Reports = new ReportsService(new CatalogRepository(c), new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c),
            new PartyPaymentRepository(c), new ExpenseRepository(c), new ChequeRepository(c), new StockRepository(c),
            new PartyLedgerService(new CatalogRepository(c), new SalesInvoiceRepository(c), new PurchaseInvoiceRepository(c), new PartyPaymentRepository(c)),
            new IncomeVoucherRepository(c));
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        async Task Buy(decimal qty, decimal cost, int day)
        {
            var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, day), supplier, null, e.Warehouse, null, null,
                [new InvoiceLineInput(e.Product, e.ProductUnit, qty, cost)]));
            await e.Purchase.PostAsync(p);
            r.Bought += (long)Math.Round(qty * cost * 100m, MidpointRounding.AwayFromZero);
        }
        await Buy(5m, 10m, 1);
        var first = await e.Draft(3m, 30m); await e.Sales.PostAsync(first, new PostSalesOptions());
        await r.Check("buy 5@10, sell 3", 2m);
        await Buy(5m, 20m, 2);
        await r.Check("buy 5@20", 7m);
        var second = await e.Draft(4m, 30m); await e.Sales.PostAsync(second, new PostSalesOptions());
        await r.Check("sell 4 more", 3m);

        var firstLine = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == first)).Lines.Single().Id;
        var open = await r.Edit.GetPostedForEditAsync(first);
        await r.Edit.EditPostedAsync(first, new EditPostedSalesInput(new DateOnly(2026, 11, 27), null, e.Customer, null, null, null,
            [new EditPostedLineInput(firstLine, e.Product, e.ProductUnit, 1m, 30m)]), open.Token);
        await r.Check("edit the OLD sale 3 -> 1", 5m);

        await e.Sales.VoidAsync(first, "غلط");
        await r.Check("void the OLD sale", 6m);
        await e.Sales.VoidAsync(second, "غلط");
        await r.Check("void the second sale", 10m);
        var sv = await r.StockValue();
        sv.ShouldBe(r.Bought, "after voiding everything the stock value must be back to what was bought, exactly\n" + string.Join("\n", r.Log));
    }
}
