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
/// 11.4: a deactivated payment method disappears from the lists a NEW voucher picks from, and every existing
/// voucher keeps its method, its number and its history. It is never a delete. The two refusals stop a shop
/// from switching off its last method or its last cash method.
/// </summary>
public class PaymentMethodLifecycleProbesTests
{
    private sealed record Env(
        AlabedDbContext Ctx, ICatalogRepository Repo, CatalogService Catalog, PaymentService Payments,
        SettingsService Settings, Guid Customer, Guid Cash, Guid Bank);

    private static async Task<Env> CreateAsync()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        var c = new AlabedDbContext(new DbContextOptionsBuilder<AlabedDbContext>().UseSqlite(conn).Options);
        await c.Database.EnsureCreatedAsync();
        var clock = new FixedClock(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc));
        ICatalogRepository cat = new CatalogRepository(c);
        ISettingsRepository set = new SettingsRepository(c);
        IUnitOfWork uow = new UnitOfWork(c);
        var seq = new DocumentSequenceRepository(c);
        var sales = new SalesInvoiceRepository(c);
        var pur = new PurchaseInvoiceRepository(c);
        var pays = new PartyPaymentRepository(c);
        var catalog = new CatalogService(cat, uow);
        var settings = new SettingsService(set, uow);
        await settings.SetTrackInventoryAsync(false);
        var paySvc = new PaymentService(pays, sales, pur, seq, uow, clock);

        var customer = await catalog.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var cash = await catalog.CreatePaymentMethodAsync("نقدي", isCash: true);
        var bank = await catalog.CreatePaymentMethodAsync("تحويل بنكي", isCash: false);
        return new Env(c, cat, catalog, paySvc, settings, customer, cash, bank);
    }

    [Fact]
    public async Task deactivating_hides_it_from_new_selection_and_leaves_the_voucher_alone()
    {
        var e = await CreateAsync();
        var voucher = await e.Payments.CreateAsync(new DateOnly(2026, 12, 2), e.Customer,
            PaymentDirection.Receipt, 500m, e.Cash, []);

        // A new voucher's picker shows only active methods.
        (await e.Repo.ListPaymentMethodsAsync()).Where(m => m.IsActive).Select(m => m.Id)
            .ShouldContain(e.Cash);
        var countBefore = (await e.Repo.ListPaymentMethodsAsync()).Count;

        await e.Catalog.SetPaymentMethodActiveAsync(e.Cash, false);

        var all = await e.Repo.ListPaymentMethodsAsync();
        all.Count.ShouldBe(countBefore);                                   // nothing was deleted
        all.Single(m => m.Id == e.Cash).IsActive.ShouldBeFalse();          // it still exists
        all.Where(m => m.IsActive).Select(m => m.Id).ShouldNotContain(e.Cash);

        // The voucher already written keeps its method, its number and its amount.
        var saved = await e.Ctx.PartyPayments.AsNoTracking().SingleAsync(p => p.Id == voucher);
        saved.PaymentMethodId.ShouldBe(e.Cash);
        saved.Amount.Piastres.ShouldBe(50000);
        saved.Number.ShouldNotBeNullOrWhiteSpace();
        saved.Status.ShouldBe(DocumentStatus.Posted);

        // And it can still be voided with its reason: history is not frozen by a method switch.
        await e.Payments.VoidAsync(voucher, "اتسجل بالغلط");
        (await e.Ctx.PartyPayments.AsNoTracking().SingleAsync(p => p.Id == voucher)).Status
            .ShouldBe(DocumentStatus.Voided);
    }

    [Fact]
    public async Task reactivating_brings_it_back_to_the_picker()
    {
        var e = await CreateAsync();
        await e.Catalog.SetPaymentMethodActiveAsync(e.Cash, false);
        await e.Catalog.SetPaymentMethodActiveAsync(e.Cash, true);
        (await e.Repo.ListPaymentMethodsAsync()).Single(m => m.Id == e.Cash).IsActive.ShouldBeTrue();
        // Idempotent: asking again for the state it is already in changes nothing and does not throw.
        await e.Catalog.SetPaymentMethodActiveAsync(e.Cash, true);
    }

    [Fact]
    public async Task the_last_active_method_cannot_be_switched_off()
    {
        var e = await CreateAsync();
        await e.Catalog.SetPaymentMethodActiveAsync(e.Cash, false);
        var ex = await Should.ThrowAsync<DomainException>(() => e.Catalog.SetPaymentMethodActiveAsync(e.Bank, false));
        ex.Message.ShouldBe("مينفعش توقف «تحويل بنكي»: دي آخر طريقة دفع شغالة، ومش هتقدر تسجل أي سند بعدها.");
    }

    [Fact]
    public async Task a_shop_may_go_cash_free_as_long_as_one_method_stays_active()
    {
        var e = await CreateAsync();
        // Cash off while a bank method is still active: allowed, and a voucher can still be recorded.
        await e.Catalog.SetPaymentMethodActiveAsync(e.Cash, false);
        (await e.Repo.ListPaymentMethodsAsync()).Single(m => m.Id == e.Cash).IsActive.ShouldBeFalse();
        var voucher = await e.Payments.CreateAsync(new DateOnly(2026, 12, 2), e.Customer,
            PaymentDirection.Receipt, 250m, e.Bank, []);
        (await e.Ctx.PartyPayments.AsNoTracking().SingleAsync(p => p.Id == voucher)).PaymentMethodId.ShouldBe(e.Bank);
    }
}
