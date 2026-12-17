using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// Tester extras: invoice history, voucher list, stocktake line delete, party edit (backend v31 patch).
public class HistoryVoucherExtraTests
{
    static PaymentService Pay(ReturnPickerTests.Env e, bool withCatalog = true) =>
        new(new PartyPaymentRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new DocumentSequenceRepository(e.Ctx), new UnitOfWork(e.Ctx),
            new FixedClock(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc)),
            catalog: withCatalog ? new CatalogRepository(e.Ctx) : null);

    [Fact]
    public async Task History_shows_every_status_newest_first_and_filters_work()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var a = await e.PostSale(1m, 10m, e.Customer);
        var b = await e.PostSale(2m, 10m, e.Customer2);
        var draft = await e.Sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 29), e.Customer, null, e.Warehouse, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 1m, 5m)]));
        await e.Sales.VoidAsync(a, "خطأ");
        var all = await e.Sales.ListInvoiceHistoryAsync();
        all.Count.ShouldBe(3);
        all.Select(r => r.Status).ShouldBe(new[] { DocumentStatus.Draft, DocumentStatus.Posted, DocumentStatus.Voided }, ignoreOrder: true);
        (await e.Sales.ListInvoiceHistoryAsync(DocumentStatus.Voided)).Single().InvoiceId.ShouldBe(a);
        (await e.Sales.ListInvoiceHistoryAsync(customerId: e.Customer2)).Single().Total.Piastres.ShouldBe(2000);
        (await e.Sales.ListInvoiceHistoryAsync(take: 2)).Count.ShouldBe(2);
        (await e.Sales.ListInvoiceHistoryAsync(from: new DateOnly(2026, 11, 30))).ShouldBeEmpty();
        (await e.Sales.ListInvoiceHistoryAsync(to: new DateOnly(2026, 11, 28))).ShouldBeEmpty();
        (await e.Sales.ListInvoiceHistoryAsync(from: new DateOnly(2026, 11, 29), to: new DateOnly(2026, 11, 29))).Count.ShouldBe(3);
        draft.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Vouchers_list_posted_only_with_names_direction_filter_and_no_voided()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var pay = Pay(e);
        var r1 = await pay.CreateAsync(new DateOnly(2026, 11, 29), e.Customer, PaymentDirection.Receipt, 100m, e.CashMethod, []);
        var r2 = await pay.CreateAsync(new DateOnly(2026, 11, 29), e.Supplier, PaymentDirection.Disbursement, 40.5m, e.CashMethod, []);
        var rows = await pay.ListVouchersAsync();
        rows.Count.ShouldBe(2);
        var rec = rows.Single(r => r.Id == r1);
        rec.PartyName.ShouldBe("عميل أول"); rec.PaymentMethodName.ShouldBe("نقدي");
        rec.Amount.Piastres.ShouldBe(10000); rec.UnallocatedAmount.Piastres.ShouldBe(10000);
        (await pay.ListVouchersAsync(direction: PaymentDirection.Disbursement)).Single().Amount.Piastres.ShouldBe(4050);
        (await pay.ListVouchersAsync(partyId: e.Customer)).Single().Id.ShouldBe(r1);
        await pay.VoidAsync(r2, "خطأ");
        (await pay.ListVouchersAsync()).Single().Id.ShouldBe(r1);
        (await Pay(e, false).ListVouchersAsync()).First().PartyName.ShouldBeNull(); // no catalog wired: names null, no crash
    }

    [Fact]
    public async Task Stocktake_line_delete_works_on_open_session_and_is_refused_after_approval_or_for_unknown_line()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        var svc = new StockCountService(new StockCountRepository(e.Ctx), new StockRepository(e.Ctx),
            new DocumentSequenceRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc)));
        var s = await svc.CreateSessionAsync(new DateOnly(2026, 11, 29), e.Warehouse);
        await svc.SetCountAsync(s, e.Product, 3m);
        await svc.RemoveCountAsync(s, e.Product);
        (await new StockCountRepository(e.Ctx).GetWithLinesAsync(s))!.Lines.ShouldBeEmpty();
        await Should.ThrowAsync<DomainException>(() => svc.RemoveCountAsync(s, e.Product));
        await svc.SetCountAsync(s, e.Product, 3m);
        await svc.ApproveAsync(s);
        await Should.ThrowAsync<DomainException>(() => svc.RemoveCountAsync(s, e.Product));
    }

    [Fact]
    public async Task Party_edit_updates_details_and_rejects_blank_name_negative_limit_and_cash_customer_rename()
    {
        await using var e = await ReturnPickerTests.Env.CreateAsync();
        await e.Catalog.UpdatePartyAsync(e.Customer, "عميل جديد", PartyType.Customer, "0100", "القاهرة", 1500.5m, null);
        var p = await new CatalogRepository(e.Ctx).GetPartyAsync(e.Customer);
        p!.Name.ShouldBe("عميل جديد"); p.CreditLimit!.Value.Piastres.ShouldBe(150050);
        await Should.ThrowAsync<DomainException>(() => e.Catalog.UpdatePartyAsync(e.Customer, "  ", PartyType.Customer, null, null, null, null));
        await Should.ThrowAsync<DomainException>(() => e.Catalog.UpdatePartyAsync(e.Customer, "x", PartyType.Customer, null, null, -1m, null));
        await Should.ThrowAsync<DomainException>(() => e.Catalog.UpdatePartyAsync(Guid.NewGuid(), "x", PartyType.Customer, null, null, null, null));
        var cash = await e.Catalog.GetOrCreateCashCustomerAsync();
        await Should.ThrowAsync<DomainException>(() => e.Catalog.UpdatePartyAsync(cash, "غير", PartyType.Customer, null, null, null, null));
        await e.Catalog.UpdatePartyAsync(cash, CatalogService.CashCustomerName, PartyType.Customer, "0100", null, null, null); // same name ok
    }
}
