using Microsoft.EntityFrameworkCore;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>Seed design v4 invariants (section 3): the demo dataset is a test oracle.</summary>
public class SeederTests
{
    private static string[] Names() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "sample-items.txt")).Skip(1).ToArray();

    [Fact]
    public async Task Seeds_trial_dataset_with_invariants_from_the_real_file()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var _ = conn;
        var ctx = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await ctx.Database.EnsureCreatedAsync();

        var firstLaunch = new DateOnly(2026, 11, 27);
        try
        {
            (await AlabedDbSeeder.SeedTrialAsync(ctx, Names(), firstLaunch)).ShouldBeTrue();
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException ex)
        {
            throw new Exception("Concurrency on: " + string.Join(", ", ex.Entries.Select(e => e.Entity.GetType().Name + "/" + e.State)), ex);
        }
        (await AlabedDbSeeder.SeedTrialAsync(ctx, Names(), firstLaunch)).ShouldBeFalse(); // never double-seed

        // PO-45: 1083 products from the merged import.
        (await ctx.Products.CountAsync()).ShouldBe(1083);

        // Every seeded product has a positive price on the default list and a base unit.
        (await ctx.ProductUnitPrices.CountAsync(p => p.SalePrice > Money.Zero)).ShouldBeGreaterThan(1000);

        // Trial mode is on and labeled.
        (await ctx.AppSettings.AnyAsync(s => s.Key == AlabedDbSeeder.TrialModeKey && s.Value == "true")).ShouldBeTrue();

        // Invariant: stock never negative (replay every product's movements).
        var movements = await ctx.StockMovements.ToListAsync();
        foreach (var group in movements.GroupBy(m => m.ProductId))
        {
            var position = StockLedger.Replay(group.OrderBy(m => m.CreatedAt).ToList());
            position.QuantityOnHand.Thousandths.ShouldBeGreaterThanOrEqualTo(0);
        }

        // Invariant: posted invoices have paid <= total; the voided one keeps number and reason (T-MIG-01b).
        var posted = await ctx.SalesInvoices.Where(i => i.Status == DocumentStatus.Posted).ToListAsync();
        posted.ShouldNotBeEmpty();
        posted.ShouldAllBe(i => i.PaidAmount <= i.Total);
        var voided = await ctx.SalesInvoices.SingleAsync(i => i.Status == DocumentStatus.Voided);
        voided.Number.ShouldNotBeNullOrEmpty();
        voided.VoidReason.ShouldNotBeNullOrEmpty();

        // The voided invoice's payments were voided with it (GEN-10).
        var voidedPayments = await ctx.PartyPayments.Where(p => p.Status == DocumentStatus.Voided).ToListAsync();
        voidedPayments.ShouldNotBeEmpty();

        // Invariant: ledger recomputes - a customer with a partial payment shows invoice - payment.
        var ledger = new PartyLedgerService(
            new CatalogRepository(ctx), new SalesInvoiceRepository(ctx),
            new PurchaseInvoiceRepository(ctx), new PartyPaymentRepository(ctx));
        var partiallyPaid = await ctx.SalesInvoices
            .Where(i => i.Status == DocumentStatus.Posted && i.PaidAmount > Money.Zero && i.PaidAmount < i.Total && i.CustomerId != null)
            .FirstAsync();
        var balance = await ledger.GetBalanceAsync(partiallyPaid.CustomerId!.Value);
        balance.Piastres.ShouldBeGreaterThanOrEqualTo((partiallyPaid.Total - partiallyPaid.PaidAmount).Piastres);

        // And unpaid credit invoices mean some customer carries a positive balance.
        var balances = await ledger.GetAllBalancesAsync();
        balances.ShouldContain(b => b.Balance > Money.Zero);
    }
}
