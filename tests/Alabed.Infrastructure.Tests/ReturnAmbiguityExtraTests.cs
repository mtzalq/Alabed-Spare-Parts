using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// v36d gate: source-line cost attribution must be provable one-to-one or refused. Quantity
/// matching alone is not proof: equal base quantities through different units, prior returns and
/// legacy aggregated movements must refuse, with no number, stock or payment side effects.
/// </summary>
public class ReturnAmbiguityExtraTests
{
    private static async Task<SalesReturnService> Svc(SalesPostingTests.Env e) => SalesReturnTests.Service(e);

    private static async Task<List<StockMovement>> Issues(SalesPostingTests.Env e, Guid saleId) =>
        await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleIssue && m.SourceDocId == saleId)
            .OrderBy(m => m.CreatedAt).ToListAsync();

    // v37 (schema15): new issues carry SourceLineId, so attribution is per line and provable (ReturnSourceIntegrityTests pins that).
    // This test is the LEGACY case: issue rows with no SourceLineId (pre-v37 data) keep the provable-or-refuse rule, so the rows are
    // made legacy-shaped (key and stamp NULL). The refusal itself is unchanged and unrelaxed.
    [Fact]
    public async Task Two_units_with_equal_base_quantity_and_different_costs_refuse_at_post_without_side_effects()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await TestStock.SeedAsync(e.Ctx, e.Product);
        var carton = await e.Catalog.CreateUnitAsync("كرتونة");
        await e.Catalog.AddProductUnitAsync(e.Product, carton, 10m);
        var cartonPu = (await e.Ctx.ProductUnits.SingleAsync(u => u.ProductId == e.Product && u.UnitId == carton)).Id;
        // 1 carton (base 10000) and 10 pieces (base 10000): quantity matching cannot tell them apart.
        var sale = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, cartonPu, 1m, 100m), new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 100m)]));
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var issues = await Issues(e, sale);
        issues.Count.ShouldBe(2);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 500, SourceLineId = NULL, CostAmount = NULL WHERE Id = {0}", issues[0].Id);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 900, SourceLineId = NULL, CostAmount = NULL WHERE Id = {0}", issues[1].Id);
        e.Ctx.ChangeTracker.Clear();
        var cartonLine = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale))
            .Lines.Single(l => l.ProductUnitId == cartonPu).Id;
        var svc = await Svc(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(cartonLine, e.Product, cartonPu, 1m, null)]));
        var movesBefore = await e.Ctx.StockMovements.CountAsync();
        var ex = await Should.ThrowAsync<DomainException>(() => svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "غامض")));
        ex.Message.ShouldContain("مش محددة بأمان");
        await e.Ctx.SaveChangesAsync(); e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.SalesReturns.SingleAsync()).Number.ShouldBeNull("a refused post consumes no number");
        (await e.Ctx.SalesReturns.SingleAsync()).Status.ShouldBe(DocumentStatus.Draft);
        (await e.Ctx.StockMovements.CountAsync()).ShouldBe(movesBefore);
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_second_return_after_a_prior_partial_return_still_uses_its_own_lines_cost()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await TestStock.SeedAsync(e.Ctx, e.Product);
        var sale = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 50m), new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 50m)]));
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var issues = await Issues(e, sale);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 500 WHERE Id = {0}", issues.Single(m => m.BaseQuantity.ToUnits() == -2m).Id);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 900 WHERE Id = {0}", issues.Single(m => m.BaseQuantity.ToUnits() == -3m).Id);
        e.Ctx.ChangeTracker.Clear();
        var lines = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines;
        var twoLine = lines.Single(l => l.BaseQuantity.ToUnits() == 2m).Id;
        var threeLine = lines.Single(l => l.BaseQuantity.ToUnits() == 3m).Id;
        var svc = await Svc(e);
        var r1 = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(twoLine, e.Product, e.ProductUnit, 1m, null)]));
        await svc.PostAsync(r1, new PostReturnOptions(RefundMethod.CreditBalance, "أول"));
        var r2 = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(threeLine, e.Product, e.ProductUnit, 2m, null)]));
        await svc.PostAsync(r2, new PostReturnOptions(RefundMethod.CreditBalance, "ثاني"));
        e.Ctx.ChangeTracker.Clear();
        var receipts = await e.Ctx.StockMovements.Where(m => m.MovementType == StockMovementType.SaleReturnReceipt).ToListAsync();
        receipts.Count.ShouldBe(2);
        receipts.Single(m => m.SourceDocId == r1).UnitCost!.Value.Piastres.ShouldBe(500);
        receipts.Single(m => m.SourceDocId == r2).UnitCost!.Value.Piastres.ShouldBe(900,
            "a prior return must not disturb the attribution of the other line's cost");
    }

    [Fact]
    public async Task A_legacy_aggregated_issue_movement_covering_two_lines_refuses()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await TestStock.SeedAsync(e.Ctx, e.Product);
        var sale = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 50m), new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 50m)]));
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var issues = await Issues(e, sale);
        issues.Count.ShouldBe(2);
        // Legacy shape (pre-v37): one combined movement instead of one per line, with no SourceLineId and no stamp.
        // v37 rows are keyed per line and are never aggregated, so the refusal applies to legacy data only.
        await e.Ctx.Database.ExecuteSqlRawAsync("DELETE FROM StockMovements WHERE Id = {0}", issues[1].Id);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET BaseQuantity = -5000, UnitCost = 700, SourceLineId = NULL, CostAmount = NULL WHERE Id = {0}", issues[0].Id);
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.First().Id;
        var svc = await Svc(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, sale, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 1m, null)]));
        var ex = await Should.ThrowAsync<DomainException>(() => svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "قديم")));
        ex.Message.ShouldContain("مش محددة بأمان");
    }

    [Fact]
    public async Task Costs_from_another_invoice_of_the_same_product_never_leak_into_this_return()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await TestStock.SeedAsync(e.Ctx, e.Product);
        var sale1 = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 50m)]));
        await e.Sales.PostAsync(sale1, new PostSalesOptions());
        var sale2 = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 28), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 50m)]));
        await e.Sales.PostAsync(sale2, new PostSalesOptions());
        // Same product, same quantity, different costs across two invoices: attribution must stay inside invoice 1.
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 500 WHERE Id = {0}", (await Issues(e, sale1)).Single().Id);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET UnitCost = 900 WHERE Id = {0}", (await Issues(e, sale2)).Single().Id);
        e.Ctx.ChangeTracker.Clear();
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale1)).Lines.Single().Id;
        var svc = await Svc(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, e.Warehouse, sale1, null,
            [new SalesReturnLineInput(line, e.Product, e.ProductUnit, 2m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        e.Ctx.ChangeTracker.Clear();
        var receipt = await e.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleReturnReceipt);
        receipt.UnitCost!.Value.Piastres.ShouldBe(500, "the return follows invoice 1's issue, never invoice 2's");
    }
}
