using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Code-review fixes: allocation validation (#1), per-line void reversal (#2), zero price/cost (#4).
public class ReviewFixTests
{
    private static PaymentService Payments(SalesPostingTests.Env e) =>
        new(new PartyPaymentRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new PurchaseInvoiceRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx),
            new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public async Task Allocation_to_another_customers_invoice_is_refused_and_consumes_no_number()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var other = await e.Catalog.CreatePartyAsync("C2", "عميل آخر", PartyType.Customer);
        var method = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var invoiceId = await e.Draft(2m, 50m); // e.Customer
        await e.Sales.PostAsync(invoiceId, new PostSalesOptions());
        var svc = Payments(e);

        // receipt from a DIFFERENT customer allocated to this invoice -> refused
        await Should.ThrowAsync<DomainException>(() => svc.CreateAsync(
            new DateOnly(2026, 11, 27), other, PaymentDirection.Receipt, 100m, method,
            [new AllocationInput(DocumentKind.SalesInvoice, invoiceId, 100m)]));

        // a valid voucher then takes the FIRST number: the refused one consumed nothing
        var ok = await svc.CreateAsync(
            new DateOnly(2026, 11, 27), e.Customer, PaymentDirection.Receipt, 100m, method,
            [new AllocationInput(DocumentKind.SalesInvoice, invoiceId, 100m)]);
        (await e.Ctx.PartyPayments.SingleAsync(p => p.Id == ok)).Number.ShouldBe("1");
    }

    [Fact]
    public async Task Receipt_cannot_allocate_to_a_purchase_invoice()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var method = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 10m)]));
        await e.Purchase.PostAsync(p);

        await Should.ThrowAsync<DomainException>(() => Payments(e).CreateAsync(
            new DateOnly(2026, 11, 27), supplier, PaymentDirection.Receipt, 10m, method,
            [new AllocationInput(DocumentKind.PurchaseInvoice, p, 10m)]));
    }

    [Fact]
    public async Task Void_reverses_each_same_product_line_at_its_own_cost()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        // one purchase invoice, TWO lines, same product, costs 10 and 20
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 10m),
             new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 20m)]));
        await e.Purchase.PostAsync(p);
        await e.Purchase.VoidAsync(p, "خطأ");

        var reversals = (await e.Ctx.StockMovements.ToListAsync())
            .Where(m => m.MovementType == StockMovementType.PurchaseReversal).ToList();
        reversals.Count.ShouldBe(2);
        reversals.Select(m => m.UnitCost!.Value.Piastres).OrderBy(x => x)
            .ShouldBe([1000L, 2000L]); // each line at ITS cost, not the last line's
    }

    [Fact]
    public async Task A_stored_zero_cost_is_a_real_cost_not_missing_data()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        // legacy-style row straight through the context (services now refuse 0 at posting)
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var invoice = new Alabed.Domain.Entities.Invoices.PurchaseInvoice(
            new DateOnly(2026, 11, 27), supplier, null, null, null, null);
        invoice.AddLine(e.Product, e.ProductUnit, "صنف",
            Alabed.Domain.Common.Quantity.FromUnits(1m), Alabed.Domain.Common.Quantity.FromUnits(1m),
            Money.Zero, DiscountKind.None, 0, null, null);
        invoice.Post("1", DateTime.UtcNow);
        e.Ctx.PurchaseInvoices.Add(invoice);
        await e.Ctx.SaveChangesAsync();

        var cost = await new PurchaseInvoiceRepository(e.Ctx).GetLastPurchaseCostAsync(e.ProductUnit);
        cost.ShouldNotBeNull();
        cost!.Value.Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task Backups_never_collide_and_prune_to_the_newest_30()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"alabed-bak-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var db = Path.Combine(dir, "t.db");
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
            { c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "CREATE TABLE t(x);"; cmd.ExecuteNonQuery(); }

            var first = await Alabed.Composition.BackupService.BackupAsync(db, dir);
            var second = await Alabed.Composition.BackupService.BackupAsync(db, dir);
            first.ShouldNotBe(second); // same second, no collision

            for (var i = 0; i < 34; i++)
                File.WriteAllText(Path.Combine(dir, $"alabed-backup-20010101-0000{i:00}.db"), "x");
            Alabed.Composition.BackupService.PruneOldBackups(dir);
            Directory.GetFiles(dir, "alabed-backup-*.db").Length.ShouldBe(30);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class ValuationFallbackTests
{
    [Fact]
    public async Task Sale_beyond_the_balance_is_refused_with_an_arabic_message_and_consumes_no_number()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        // balance after the purchase: 5
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 5m, 10m)]));
        await e.Purchase.PostAsync(p);

        var tooMuch = await e.Draft(6m, 15m);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Sales.PostAsync(tooMuch, new PostSalesOptions()));
        ex.Message.ShouldContain("مينفعش تبيع أكتر من كده");
        ex.Message.ShouldContain("5 بس");

        var ok = await e.Draft(1m, 15m);
        (await e.Sales.PostAsync(ok, new PostSalesOptions())).Number.ShouldBe("1");
        (await e.Ctx.StockMovements.CountAsync(m => m.MovementType == StockMovementType.SaleIssue)).ShouldBe(1);
    }

    [Fact]
    public async Task Two_lines_of_one_product_post_with_one_replay_each()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(trackInventory: true);
        var supplier = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
            new DateOnly(2026, 11, 27), supplier, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 10m)]));
        await e.Purchase.PostAsync(p);

        // two lines, same product: both valued from the same cached replay
        var saleId = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(
            new DateOnly(2026, 11, 27), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 2m, 15m),
             new InvoiceLineInput(e.Product, e.ProductUnit, 3m, 15m)]));
        await e.Sales.PostAsync(saleId, new PostSalesOptions());

        var issues = (await e.Ctx.StockMovements.ToListAsync())
            .Where(m => m.MovementType == StockMovementType.SaleIssue).ToList();
        issues.Count.ShouldBe(2);
        issues.ShouldAllBe(m => m.UnitCost!.Value.Piastres == 1000);
    }
}
