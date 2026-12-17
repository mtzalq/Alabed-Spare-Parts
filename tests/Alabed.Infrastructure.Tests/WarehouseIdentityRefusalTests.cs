using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-66: a document with no recorded warehouse is never given "the first warehouse". It is refused before any number or write,
/// with Arabic guidance. A recorded warehouse (main or not) is kept as is.</summary>
public class WarehouseIdentityRefusalTests
{
    private static PurchaseReturnService PurchaseReturns(SalesPostingTests.Env e) => new(
        new PurchaseReturnRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx), new CatalogRepository(e.Ctx),
        new StockRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
        new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));

    private static async Task<(int Movements, int Payments, int Numbers)> Snapshot(AlabedDbContext c) =>
        (await c.StockMovements.CountAsync(), await c.PartyPayments.CountAsync(), await c.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM DocumentSequences").SingleAsync());

    private static void Guidance(Exception ex, string what)
    {
        ex.Message.ShouldContain(what);
        ex.Message.ShouldContain("من غير مخزن محدد");
        ex.Message.ShouldContain("اختار المخزن");
    }

    [Fact]
    public async Task Sales_invoice_without_a_warehouse_is_refused_atomically()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var id = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), e.Customer, null, null, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 10m)]));
        var before = await Snapshot(e.Ctx);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(id, new PostSalesOptions()));
        Guidance(ex, "فاتورة البيع");
        e.Ctx.ChangeTracker.Clear();
        var inv = await e.Ctx.SalesInvoices.SingleAsync();
        inv.Status.ShouldBe(DocumentStatus.Draft); inv.Number.ShouldBeNull(); inv.WarehouseId.ShouldBeNull("no guess was written");
        (await Snapshot(e.Ctx)).ShouldBe(before);
    }

    [Fact]
    public async Task Purchase_invoice_without_a_warehouse_is_refused_atomically()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, null, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 10m)]));
        var before = await Snapshot(e.Ctx);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Purchase.PostAsync(id));
        Guidance(ex, "فاتورة الشراء");
        e.Ctx.ChangeTracker.Clear();
        var inv = await e.Ctx.PurchaseInvoices.SingleAsync();
        inv.Status.ShouldBe(DocumentStatus.Draft); inv.Number.ShouldBeNull(); inv.WarehouseId.ShouldBeNull();
        (await Snapshot(e.Ctx)).ShouldBe(before);
    }

    [Fact]
    public async Task Sales_return_without_a_warehouse_is_refused_atomically()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var svc = SalesReturnTests.Service(e);
        var rid = await svc.CreateDraftAsync(new CreateSalesReturnInput(new DateOnly(2026, 11, 30), e.Customer, null, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 1m, 10m)]));
        var before = await Snapshot(e.Ctx);
        var ex = await Should.ThrowAsync<DomainException>(() => svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "سبب")));
        Guidance(ex, "مرتجع المبيعات");
        e.Ctx.ChangeTracker.Clear();
        var ret = await e.Ctx.SalesReturns.SingleAsync();
        ret.Status.ShouldBe(DocumentStatus.Draft); ret.Number.ShouldBeNull(); ret.WarehouseId.ShouldBeNull();
        (await Snapshot(e.Ctx)).ShouldBe(before);
    }

    [Fact]
    public async Task Purchase_return_without_a_warehouse_is_refused_atomically()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var svc = PurchaseReturns(e);
        var rid = await svc.CreateDraftAsync(new CreatePurchaseReturnInput(new DateOnly(2026, 11, 30), sup, null, null, null,
            [new SalesReturnLineInput(null, e.Product, e.ProductUnit, 1m, 10m)]));
        var before = await Snapshot(e.Ctx);
        var ex = await Should.ThrowAsync<DomainException>(() => svc.PostAsync(rid, new PostReturnOptions(RefundMethod.CreditBalance, "سبب")));
        Guidance(ex, "مرتجع المشتريات");
        e.Ctx.ChangeTracker.Clear();
        var ret = await e.Ctx.PurchaseReturns.SingleAsync();
        ret.Status.ShouldBe(DocumentStatus.Draft); ret.Number.ShouldBeNull(); ret.WarehouseId.ShouldBeNull();
        (await Snapshot(e.Ctx)).ShouldBe(before);
    }

    [Fact]
    public async Task A_recorded_non_main_warehouse_is_kept_unchanged_on_post()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var branch = await e.Catalog.CreateWarehouseAsync("أ-فرع");        // sorts before the main by name and is not main
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var id = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 27), sup, null, branch, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 10m)]));
        await e.Purchase.PostAsync(id);
        e.Ctx.ChangeTracker.Clear();
        (await e.Ctx.PurchaseInvoices.SingleAsync()).WarehouseId.ShouldBe(branch);
        (await e.Ctx.StockMovements.Where(m => m.SourceDocId == id).Select(m => m.WarehouseId).Distinct().ToListAsync()).ShouldBe([branch]);
    }
}
