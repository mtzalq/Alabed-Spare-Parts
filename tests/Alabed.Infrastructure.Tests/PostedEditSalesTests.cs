using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-51 posted sales edit: delta stock, StockGuard on the extra, stale token, triggers, audit.</summary>
public class PostedEditSalesTests
{
    private sealed record Ctx(SalesPostingTests.Env E, SalesInvoiceEditService Edit, Guid SaleId, Guid LineId);

    private static async Task<Ctx> StartAsync(decimal bought = 10m, decimal sold = 4m, decimal buyCost = 10m)
    {
        var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        await PostedDocumentGuards.ApplySqliteAsync(e.Ctx);
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, bought, buyCost)]));
        await e.Purchase.PostAsync(p);
        var sale = await e.Draft(sold, 20m);
        await e.Sales.PostAsync(sale, new PostSalesOptions());
        var line = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == sale)).Lines.Single();
        var edit = new SalesInvoiceEditService(new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)),
            new PostedEditGate(e.Ctx), new AuditLogRepository(e.Ctx),
            new SalesReturnRepository(e.Ctx), new InstallmentRepository(e.Ctx));
        return new Ctx(e, edit, sale, line.Id);
    }

    private static EditPostedSalesInput Input(Ctx c, decimal qty, decimal price = 20m, Guid? lineId = null) =>
        new(new DateOnly(2026, 11, 27), null, c.E.Customer, null, null, null,
            [new EditPostedLineInput(lineId ?? c.LineId, c.E.Product, c.E.ProductUnit, qty, price)]);

    private static async Task<decimal> OnHand(Ctx c)
    {
        c.E.Ctx.ChangeTracker.Clear();
        var inv = new InventoryService(new StockRepository(c.E.Ctx), new SettingsRepository(c.E.Ctx));
        return (await inv.GetPositionAsync(c.E.Product, c.E.Warehouse)).QuantityOnHand.ToUnits();
    }

    private static async Task<long> TriggerCount(Ctx c)
    {
        await using var cmd = c.E.Ctx.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND name LIKE 'trg_%Invoices_posted_guard'";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Qty_increase_checks_only_the_extra_and_moves_only_the_delta()
    {
        var c = await StartAsync(); await using var _e = c.E; // balance 6 after the sale of 4
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        var number = open.Invoice.Number;

        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 6m), open.Token); // extra 2 <= 6
        (await OnHand(c)).ShouldBe(4m);
        var inv = await c.E.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync();
        inv.Number.ShouldBe(number);
        inv.Total.Piastres.ShouldBe(12000);
        inv.Lines.Single().Quantity.ToUnits().ShouldBe(6m);
        (await c.E.Ctx.StockMovements.CountAsync(m => m.MovementType == StockMovementType.SaleIssue)).ShouldBe(2); // original + delta
        (await TriggerCount(c)).ShouldBe(2);

        // extra 7 > balance 4 refuses with the posting wording, nothing changes
        var again = await c.Edit.GetPostedForEditAsync(c.SaleId);
        var ex = await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId, Input(c, 13m), again.Token));
        ex.Message.ShouldBe("الرصيد المتاح من «بلية 30205» هو 4 بس، مينفعش تبيع أكتر من كده.");
        (await OnHand(c)).ShouldBe(4m);
        (await c.E.Ctx.SalesInvoices.SingleAsync()).Total.Piastres.ShouldBe(12000);
        (await TriggerCount(c)).ShouldBe(2);
    }

    [Fact]
    public async Task Qty_decrease_returns_stock_at_the_original_cost_and_is_audited()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 1m), open.Token);
        (await OnHand(c)).ShouldBe(9m);
        var back = await c.E.Ctx.StockMovements.SingleAsync(m => m.MovementType == StockMovementType.SaleReturnReceipt);
        back.BaseQuantity.ToUnits().ShouldBe(3m);
        back.UnitCost!.Value.Piastres.ShouldBe(1000);
        back.Date.ShouldBe(new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc)); // edit instant
        var audit = await c.E.Ctx.AuditLogs.SingleAsync(a => a.Action == "SalesInvoice.Edit");
        audit.Reason!.ShouldContain("قبل:");
        audit.Reason!.ShouldContain("بعد:");
        (await c.E.Ctx.SalesInvoices.SingleAsync()).UpdatedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Stale_token_is_refused_and_a_second_edit_needs_the_new_token()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 5m), open.Token);
        var ex = await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId, Input(c, 3m), open.Token));
        ex.Message.ShouldBe("الفاتورة اتغيرت، افتحها تاني.");
        var fresh = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 3m), fresh.Token);
        (await OnHand(c)).ShouldBe(7m);
    }

    [Fact]
    public async Task Added_line_draws_stock_removed_line_returns_it_and_drafts_are_refused()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        // replace the only line: remove it (+4), add a new one of 2 (-2)
        var input = new EditPostedSalesInput(new DateOnly(2026, 11, 27), null, c.E.Customer, null, null, "ملاحظة",
            [new EditPostedLineInput(null, c.E.Product, c.E.ProductUnit, 2m, 30m)]);
        await c.Edit.EditPostedAsync(c.SaleId, input, open.Token);
        (await OnHand(c)).ShouldBe(8m);
        var inv = await c.E.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync();
        inv.Total.Piastres.ShouldBe(6000);
        inv.Notes.ShouldBe("ملاحظة");

        var draft = await c.E.Draft(1m, 10m);
        await Should.ThrowAsync<DomainException>(() => c.Edit.GetPostedForEditAsync(draft));
    }

    [Fact]
    public async Task Customer_change_is_refused_when_the_invoice_has_a_return()
    {
        var c = await StartAsync(); await using var _e = c.E;
        var svc = SalesReturnTests.Service(c.E);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), c.E.Customer, null, c.SaleId, null,
            [new SalesReturnLineInput(c.LineId, c.E.Product, c.E.ProductUnit, 1m, null)]));
        await svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "عيب"));
        c.E.Ctx.ChangeTracker.Clear();

        var other = await c.E.Catalog.CreatePartyAsync("C2", "عميل تاني", PartyType.Customer);
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        var input = new EditPostedSalesInput(new DateOnly(2026, 11, 27), null, other, null, null, null,
            [new EditPostedLineInput(c.LineId, c.E.Product, c.E.ProductUnit, 4m, 20m)]);
        await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId, input, open.Token));
        // the returned line cannot change either
        await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId, Input(c, 3m), open.Token));
        // untouched line values with the same customer are fine
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 4m), open.Token);
    }
    [Fact]
    public async Task Below_paid_refusal_clears_tracked_edits_before_the_next_save()
    {
        var c = await StartAsync(); await using var e = c.E;
        var inv = await e.Ctx.SalesInvoices.SingleAsync();
        inv.ApplyPaymentState(Money.FromPounds(60m));
        await e.Ctx.SaveChangesAsync();
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId, Input(c, 1m), open.Token));
        await e.Ctx.SaveChangesAsync(); // must not accidentally persist the refused mutation
        (await OnHand(c)).ShouldBe(6m);
        var saved = await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync();
        saved.Total.Piastres.ShouldBe(8000);
        saved.Lines.Single().Quantity.ToUnits().ShouldBe(4m);
        (await e.Ctx.AuditLogs.CountAsync(a => a.Action == SalesInvoiceEditService.AuditAction)).ShouldBe(0);
        (await TriggerCount(c)).ShouldBe(2);
    }

    [Fact]
    public async Task Two_lines_of_the_same_product_do_not_throw_and_guard_the_combined_delta()
    {
        var c = await StartAsync(); await using var e = c.E;
        var open = await c.Edit.GetPostedForEditAsync(c.SaleId);
        var input = Input(c, 5m) with { Lines = [
            new EditPostedLineInput(c.LineId, e.Product, e.ProductUnit, 5m, 20m),
            new EditPostedLineInput(null, e.Product, e.ProductUnit, 2m, 20m)] };
        await c.Edit.EditPostedAsync(c.SaleId, input, open.Token);
        (await OnHand(c)).ShouldBe(3m);
        var fresh = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId,
            input with { Lines = [new EditPostedLineInput(c.LineId, e.Product, e.ProductUnit, 11m, 20m)] }, fresh.Token));
        (await OnHand(c)).ShouldBe(3m);
    }

    [Fact]
    public async Task Token_advances_even_when_two_edits_share_one_clock_instant()
    {
        var c = await StartAsync(); await using var e = c.E;
        var first = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 5m), first.Token);
        var second = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 6m), second.Token);
        var third = await c.Edit.GetPostedForEditAsync(c.SaleId);
        third.Token.ShouldBeGreaterThan(second.Token);
        await Should.ThrowAsync<DomainException>(() => c.Edit.EditPostedAsync(c.SaleId, Input(c, 4m), second.Token));
    }

    [Fact]
    public async Task Gate_rollback_restores_saved_rows_and_the_actual_trigger_protection()
    {
        var c = await StartAsync(); await using var e = c.E;
        await Should.ThrowAsync<InvalidOperationException>(() => new PostedEditGate(e.Ctx).RunAsync(async () =>
        {
            var inv = await e.Ctx.SalesInvoices.SingleAsync();
            inv.EditPostedHeader(inv.Date, inv.TimeUtc, inv.CustomerId, inv.PriceListId, inv.WarehouseId, inv.DueDate, "changed");
            await e.Ctx.SaveChangesAsync();
            throw new InvalidOperationException("injected failure after save");
        }));
        (await e.Ctx.SalesInvoices.SingleAsync()).Notes.ShouldBeNull();
        (await TriggerCount(c)).ShouldBe(2);
        await Should.ThrowAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            e.Ctx.Database.ExecuteSqlRawAsync("UPDATE SalesInvoices SET Notes='outside gate'"));
        await c.Edit.EditPostedAsync(c.SaleId, Input(c, 3m), (await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        await Should.ThrowAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            e.Ctx.Database.ExecuteSqlRawAsync("UPDATE SalesInvoices SET Notes='outside gate'"));
    }

    private static ReportsService Reports(Ctx c)
    {
        var db = c.E.Ctx; var cat = new CatalogRepository(db);
        var sales = new SalesInvoiceRepository(db); var pur = new PurchaseInvoiceRepository(db);
        var pay = new PartyPaymentRepository(db);
        return new ReportsService(cat, sales, pur, pay, new ExpenseRepository(db), new ChequeRepository(db),
            new StockRepository(db), new PartyLedgerService(cat, sales, pur, pay));
    }

    [Fact]
    public async Task Added_quantity_uses_current_cost_profit_sums_the_snapshots_and_void_unwinds_the_net()
    {
        var c = await StartAsync(); await using var e = c.E; // original issue 4 at10
        var supplier = (await e.Ctx.PurchaseInvoices.SingleAsync()).SupplierId!.Value;
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026,11,27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product,e.ProductUnit,6m,30m)]));
        await e.Purchase.PostAsync(p); // six at10 + six at30 => current20
        await c.Edit.EditPostedAsync(c.SaleId, Input(c,6m), (await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        var issues = await e.Ctx.StockMovements.Where(m => m.SourceDocId == c.SaleId).ToListAsync();
        issues.Count.ShouldBe(2);
        issues.ShouldAllBe(m => m.SourceLineId == c.LineId);
        issues.Select(m => m.UnitCost!.Value.Piastres).Order().ToArray().ShouldBe(new long[] {1000,2000});
        var report = await Reports(c).GetSalesAndProfitAsync(new DateOnly(2026,11,27),new DateOnly(2026,11,27));
        report.TotalCost.Piastres.ShouldBe(8000); // 4x10 + 2x20, not6x10
        report.GrossProfit.Piastres.ShouldBe(4000);
        // Candidate LIFO: added2 at20, then original1 at10. Exact total50.
        await c.Edit.EditPostedAsync(c.SaleId,Input(c,3m),(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        var back = await e.Ctx.StockMovements.Where(m => m.SourceDocId==c.SaleId && m.MovementType==StockMovementType.SaleReturnReceipt).ToListAsync();
        back.Sum(m=>m.CostAmount!.Value.Piastres).ShouldBe(5000);
        var fresh = await c.Edit.GetPostedForEditAsync(c.SaleId);
        await e.Sales.VoidAsync(c.SaleId,"اختبار");
        (await OnHand(c)).ShouldBe(16m);
        var all = await e.Ctx.StockMovements.Where(m=>m.SourceDocId==c.SaleId).ToListAsync();
        all.Sum(m=>m.CostAmount!.Value.Piastres).ShouldBe(0);
        // No hidden voucher was written by edits/void.
        (await e.Ctx.PartyPayments.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Legacy_unambiguous_mapping_is_backfilled_but_ambiguous_history_is_untouched()
    {
        var c = await StartAsync(); await using var e=c.E;
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET SourceLineId=NULL");
        await SchemaUpgrades.EnsureStockSourceLineAsync(e.Ctx);
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.SingleAsync(m=>m.SourceDocId==c.SaleId)).SourceLineId.ShouldBe(c.LineId);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE StockMovements SET SourceLineId=NULL");
        await new StockRepository(e.Ctx).AddMovementAsync(new StockMovement(e.Product,e.Warehouse,null,
            Quantity.FromUnits(-1m),Money.FromPounds(10m),StockMovementType.SaleIssue,
            DocumentKind.SalesInvoice,c.SaleId,DateTime.UtcNow,DateTime.UtcNow));
        await e.Ctx.SaveChangesAsync();
        await SchemaUpgrades.EnsureStockSourceLineAsync(e.Ctx);
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.StockMovements.Where(m=>m.SourceDocId==c.SaleId).ToListAsync()).ShouldAllBe(m=>m.SourceLineId==null);
        var ex=await Should.ThrowAsync<DomainException>(()=>c.Edit.EditPostedAsync(c.SaleId,Input(c,3m),
            (e.Ctx.SalesInvoices.Single().UpdatedAt ?? e.Ctx.SalesInvoices.Single().PostedAt)!.Value));
        ex.Message.ShouldContain("تكلفة السطر القديم");
    }

    [Fact]
    public async Task Switching_units_uses_base_quantity_and_unchanged_unit_keeps_its_old_factor()
    {
        var c=await StartAsync(bought:100m); await using var e=c.E;
        var box=await e.Catalog.CreateUnitAsync("علبة");
        await e.Catalog.AddProductUnitAsync(e.Product,box,10m);
        var boxId=(await e.Ctx.ProductUnits.SingleAsync(u=>u.ProductId==e.Product&&u.UnitId==box)).Id;
        var input=Input(c,1m) with {Lines=[new EditPostedLineInput(c.LineId,e.Product,boxId,1m,200m)]};
        await c.Edit.EditPostedAsync(c.SaleId,input,(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        (await OnHand(c)).ShouldBe(90m);
        var saved=(await e.Ctx.SalesInvoices.Include(i=>i.Lines).SingleAsync()).Lines.Single();
        saved.UnitName.ShouldBe("علبة"); saved.UnitConversionFactor!.Value.ToUnits().ShouldBe(10m);
        await e.Catalog.UpdateProductUnitAsync(e.Product,boxId,12m,null);
        await c.Edit.EditPostedAsync(c.SaleId,input with {Lines=[new EditPostedLineInput(c.LineId,e.Product,boxId,2m,200m)]},
            (await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        (await OnHand(c)).ShouldBe(80m); // old factor10, not today's12
        saved=(await e.Ctx.SalesInvoices.Include(i=>i.Lines).SingleAsync()).Lines.Single();
        saved.BaseQuantity.ToUnits().ShouldBe(20m);
        saved.UnitConversionFactor!.Value.ToUnits().ShouldBe(10m);
    }

    [Fact]
    public async Task Return_after_edit_uses_the_lines_net_snapshot_and_edit_day_movement_is_reported()
    {
        var c=await StartAsync(); await using var e=c.E;
        await c.Edit.EditPostedAsync(c.SaleId,Input(c,6m),(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        var svc=SalesReturnTests.Service(e);
        var rid=await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,28),e.Customer,null,c.SaleId,null,
            [new SalesReturnLineInput(c.LineId,e.Product,e.ProductUnit,1m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"اختبار"));
        var movement=await e.Ctx.StockMovements.SingleAsync(m=>m.SourceDocId==rid);
        movement.UnitCost!.Value.Piastres.ShouldBe(1000);
        var report=await Reports(c).GetItemMovementsAsync(e.Product,e.Warehouse);
        report.ShouldContain(r=>r.Date==new DateTime(2026,11,28,9,0,0,DateTimeKind.Utc)
            && r.BaseQuantity.ToUnits()==-2m);
        (await c.Edit.GetEditMarkAsync(c.SaleId))!.LastEditedAtUtc.ShouldBe(new DateTime(2026,11,28,9,0,0,DateTimeKind.Utc));
    }

    [Fact]
    public async Task Fractional_reductions_then_void_reverse_every_stored_piastre_exactly()
    {
        var c=await StartAsync(bought:10m,sold:0.333m,buyCost:3m); await using var e=c.E;
        // Original0.333x3 rounds to100 piastres, so fractional shares need exact remainder handling.
        foreach(var q in new[]{0.222m,0.111m,0.05m})
            await c.Edit.EditPostedAsync(c.SaleId,Input(c,q),(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        await e.Sales.VoidAsync(c.SaleId,"إلغاء الباقي");
        var rows=await e.Ctx.StockMovements.Where(m=>m.SourceDocId==c.SaleId).ToListAsync();
        rows.Sum(m=>m.BaseQuantity.Thousandths).ShouldBe(0);
        rows.Sum(m=>m.CostAmount!.Value.Piastres).ShouldBe(0);
        (await OnHand(c)).ShouldBe(10m);
    }

    [Fact]
    public async Task Repeated_increases_and_reductions_then_return_and_return_void_preserve_layers()
    {
        var c=await StartAsync(bought:10m,sold:0.333m,buyCost:3m); await using var e=c.E;
        foreach(var q in new[]{0.666m,0.444m,0.777m,0.555m})
            await c.Edit.EditPostedAsync(c.SaleId,Input(c,q),(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        var svc=SalesReturnTests.Service(e);
        var rid=await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,28),e.Customer,null,c.SaleId,null,
            [new SalesReturnLineInput(c.LineId,e.Product,e.ProductUnit,0.555m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"الباقي"));
        var rows=await e.Ctx.StockMovements.Where(m=>m.SourceDocId==c.SaleId||m.SourceDocId==rid).ToListAsync();
        rows.Sum(m=>m.BaseQuantity.Thousandths).ShouldBe(0);
        rows.Sum(m=>m.CostAmount!.Value.Piastres).ShouldBe(0);
        await svc.VoidAsync(rid,"إلغاء المرتجع");
        await c.Edit.EditPostedAsync(c.SaleId,Input(c,0.333m),(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        await e.Sales.VoidAsync(c.SaleId,"إلغاء البيع");
        rows=await e.Ctx.StockMovements.Where(m=>m.SourceDocId==c.SaleId||m.SourceDocId==rid).ToListAsync();
        rows.Sum(m=>m.BaseQuantity.Thousandths).ShouldBe(0);
        rows.Sum(m=>m.CostAmount!.Value.Piastres).ShouldBe(0);
    }

    [Fact]
    public async Task A_partial_return_blocks_affected_line_edit_and_does_not_change_return_cap()
    {
        var c=await StartAsync(); await using var e=c.E;
        var svc=SalesReturnTests.Service(e);
        var rid=await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,28),e.Customer,null,c.SaleId,null,
            [new SalesReturnLineInput(c.LineId,e.Product,e.ProductUnit,1m,null)]));
        await svc.PostAsync(rid,new PostReturnOptions(RefundMethod.CreditBalance,"جزء"));
        await Should.ThrowAsync<DomainException>(()=>c.Edit.EditPostedAsync(c.SaleId,Input(c,5m),
            (e.Ctx.SalesInvoices.Single().UpdatedAt??e.Ctx.SalesInvoices.Single().PostedAt)!.Value));
        var tooMuch=await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026,11,28),e.Customer,null,c.SaleId,null,
            [new SalesReturnLineInput(c.LineId,e.Product,e.ProductUnit,4m,null)]));
        await Should.ThrowAsync<DomainException>(()=>svc.PostAsync(tooMuch,new PostReturnOptions(RefundMethod.CreditBalance,"زيادة")));
    }

    [Fact]
    public async Task Schema14_upgrade_adds_nullable_cost_columns_and_keeps_legacy_costs_null()
    {
        var c=await StartAsync(); await using var e=c.E;
        await e.Ctx.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements DROP COLUMN SourceLineId");
        await e.Ctx.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements DROP COLUMN CostAmount");
        await e.Ctx.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements DROP COLUMN CostLayerId");
        await e.Ctx.Database.ExecuteSqlRawAsync("PRAGMA user_version=14");
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        e.Ctx.ChangeTracker.Clear();
        var rows=await e.Ctx.StockMovements.ToListAsync();
        rows.ShouldAllBe(m=>m.CostAmount==null&&m.CostLayerId==null);
        rows.Single(m=>m.SourceDocId==c.SaleId).SourceLineId.ShouldBe(c.LineId);
        await c.Edit.EditPostedAsync(c.SaleId,Input(c,2m),(await c.Edit.GetPostedForEditAsync(c.SaleId)).Token);
        await e.Sales.VoidAsync(c.SaleId,"اختبار mixed legacy/new");
        rows=await e.Ctx.StockMovements.Where(m=>m.SourceDocId==c.SaleId).ToListAsync();
        rows.Sum(m=>(m.CostAmount??m.UnitCost!.Value.Times(m.BaseQuantity)).Piastres).ShouldBe(0);
    }

    [Fact]
    public async Task Signed_cost_snapshot_is_enforced_and_opening_cost_change_updates_it()
    {
        var c=await StartAsync(); await using var e=c.E;
        Should.Throw<DomainException>(()=>new StockMovement(e.Product,e.Warehouse,null,Quantity.FromUnits(-1m),
            Money.FromPounds(1m),StockMovementType.SaleIssue,DocumentKind.SalesInvoice,c.SaleId,
            DateTime.UtcNow,DateTime.UtcNow,costAmount:Money.FromPounds(1m)));
        var opening=new StockMovement(e.Product,e.Warehouse,null,Quantity.FromUnits(0.333m),null,
            StockMovementType.OpeningBalance,DocumentKind.OpeningBalance,Guid.NewGuid(),DateTime.UtcNow,DateTime.UtcNow);
        opening.CostAmount.ShouldBeNull();
        opening.SetOpeningCost(Money.FromPounds(3m));
        opening.CostAmount!.Value.Piastres.ShouldBe(100);
        var position=Alabed.Domain.Services.StockLedger.Replay(new[]{opening});
        position.StockValue.Piastres.ShouldBe(100);
    }

    [Fact]
    public async Task Incomplete_unreleased_schema15_fails_clearly_without_recreating_data()
    {
        var c=await StartAsync(); await using var e=c.E;
        await e.Ctx.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements DROP COLUMN CostAmount");
        await e.Ctx.Database.ExecuteSqlRawAsync("PRAGMA user_version=15");
        var ex=await Should.ThrowAsync<InvalidOperationException>(()=>SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx));
        ex.Message.ShouldContain("Schema15 is incomplete");
        (await e.Ctx.SalesInvoices.CountAsync()).ShouldBe(1);
    }

}
