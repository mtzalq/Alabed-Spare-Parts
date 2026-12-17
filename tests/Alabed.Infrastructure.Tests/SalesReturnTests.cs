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

/// RET acceptance: T-RET-02a/02b/03a/03b/06a/07a + reverse movement + ledger integration.
public class SalesReturnTests
{
    public static SalesReturnService Service(SalesPostingTests.Env e) =>
        new(new SalesReturnRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new CatalogRepository(e.Ctx), new StockRepository(e.Ctx),
            new DocumentSequenceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc)),
            new AuditLogRepository(e.Ctx));

    private async Task<(SalesPostingTests.Env e, Guid invoiceId, Guid invoiceLineId)> PostedInvoice(decimal qty, decimal price, bool track = false)
    {
        var e = await SalesPostingTests.Env.CreateAsync(track);
        if (track)
        {
            // stock in via purchase so the sale can post
            var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
            var p = await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(
                new DateOnly(2026, 11, 27), sup, null, e.Warehouse, null, null,
                [new InvoiceLineInput(e.Product, e.ProductUnit, 100m, 10m)]));
            await e.Purchase.PostAsync(p);
        }
        var id = await e.Draft(qty, price);
        await e.Sales.PostAsync(id, new PostSalesOptions());
        var inv = await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == id);
        return (e, id, inv.Lines.Single().Id);
    }

    [Fact]
    public async Task T_RET_02a_linked_return_refuses_more_than_sold_minus_previously_returned()
    {
        var (e, invoiceId, lineId) = await PostedInvoice(10m, 25m);
        await using var _ = e;
        var svc = Service(e);

        // first return of 4 posts fine
        var r1 = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));
        await svc.PostAsync(r1, new PostReturnOptions(RefundMethod.CreditBalance, "عيب مصنعي"));

        // second return of 7 > remaining 6 -> refused
        var r2 = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 7m, null)]));
        await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(r2, new PostReturnOptions(RefundMethod.CreditBalance, "عيب مصنعي")));

        // exactly 6 -> accepted (T-RET-06a)
        var r3 = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 6m, null)]));
        await svc.PostAsync(r3, new PostReturnOptions(RefundMethod.CreditBalance, "عيب مصنعي"));
    }

    [Fact]
    public async Task T_RET_02b_linked_line_uses_original_price_even_after_price_change()
    {
        var (e, invoiceId, lineId) = await PostedInvoice(2m, 25m);
        await using var _ = e;
        var svc = Service(e);

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 1m, 999m)])); // manual price ignored on linked line

        var ret = await e.Ctx.SalesReturns.Include(r => r.Lines).SingleAsync(r => r.Id == retId);
        ret.Lines.Single().UnitPrice.Piastres.ShouldBe(2500);
        ret.Total.Piastres.ShouldBe(2500);
    }

    [Fact]
    public async Task T_RET_03a_credit_balance_lowers_customer_debt()
    {
        var (e, invoiceId, lineId) = await PostedInvoice(4m, 75m); // 300
        await using var _ = e;
        var svc = Service(e);
        var ledger = () => new PartyLedgerService(
            new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SalesReturnRepository(e.Ctx), new PurchaseReturnRepository(e.Ctx));

        (await ledger().GetBalanceAsync(e.Customer)).Piastres.ShouldBe(30000);

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));
        await svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        (await ledger().GetBalanceAsync(e.Customer)).Piastres.ShouldBe(0);
        var statement = await ledger().GetStatementAsync(e.Customer);
        statement.Entries.ShouldContain(en => en.DocumentKindValue == DocumentKind.SalesReturn && en.Credit.Piastres == 30000);
    }

    [Fact]
    public async Task T_RET_03b_cash_refund_creates_a_disbursement_voucher()
    {
        var e = await SalesPostingTests.Env.CreateAsync();
        await using var _ = e;
        var method = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var invoiceId = await e.Draft(4m, 75m);
        await e.Sales.PostAsync(invoiceId, new PostSalesOptions(FullCashPayment: true, PaymentMethodId: method));
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId)).Lines.Single().Id;
        var svc = Service(e);

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));
        await svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CashRefund, "مرتجع", method));

        var ret = await e.Ctx.SalesReturns.SingleAsync(r => r.Id == retId);
        ret.RefundPaymentId.ShouldNotBeNull();
        var voucher = await e.Ctx.PartyPayments.SingleAsync(p => p.Id == ret.RefundPaymentId);
        voucher.Direction.ShouldBe(PaymentDirection.Disbursement);
        voucher.Amount.Piastres.ShouldBe(30000);
        voucher.PartyId.ShouldBe(e.Customer);
    }

    [Fact]
    public async Task Cash_refund_is_refused_while_the_customer_still_owes()
    {
        var (e, invoiceId, lineId) = await PostedInvoice(4m, 75m); // unpaid: debt 300
        await using var _ = e;
        var svc = Service(e);
        var method = await e.Catalog.CreatePaymentMethodAsync("نقدي");

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));

        var ex = await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CashRefund, "مرتجع", method)));
        ex.Message.ShouldContain("الرد النقدي غير متاح");

        // the same return settles fine as credit on account
        await svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));
        var ledger = new PartyLedgerService(
            new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx), new PurchaseInvoiceRepository(e.Ctx),
            new PartyPaymentRepository(e.Ctx), new SalesReturnRepository(e.Ctx), new PurchaseReturnRepository(e.Ctx));
        (await ledger.GetBalanceAsync(e.Customer)).Piastres.ShouldBe(0);
    }

    [Fact]
    public async Task T_RET_07a_reason_is_required_at_posting()
    {
        var (e, invoiceId, lineId) = await PostedInvoice(1m, 25m);
        await using var _ = e;
        var svc = Service(e);

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 1m, null)]));

        await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, " ")));
        await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(retId, new PostReturnOptions(RefundMethod.None, "سبب")));
    }

    [Fact]
    public async Task RET_04_posting_returns_stock_at_the_cost_it_left_at()
    {
        var (e, invoiceId, lineId) = await PostedInvoice(5m, 25m, track: true);
        await using var _ = e;
        var svc = Service(e);

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, e.Warehouse, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 2m, null)]));
        await svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        var movement = (await e.Ctx.StockMovements.ToListAsync())
            .Last(m => m.MovementType == StockMovementType.SaleReturnReceipt);
        movement.BaseQuantity.Thousandths.ShouldBe(2000); // goods back in
        movement.UnitCost!.Value.Piastres.ShouldBe(1000);       // original purchase cost 10.00
        movement.SourceDocType.ShouldBe(DocumentKind.SalesReturn);

        // on hand: 100 purchased - 5 sold + 2 returned = 97
        var stock = new StockRepository(e.Ctx);
        var position = Alabed.Domain.Services.StockLedger.Replay(
            await stock.GetMovementsAsync(e.Product, e.Warehouse));
        position.QuantityOnHand.Thousandths.ShouldBe(97000);
    }
}

public class ReturnDefectTests
{
    [Fact]
    public async Task DEF_92_two_lines_on_one_source_line_are_capped_together()
    {
        var e = await SalesPostingTests.Env.CreateAsync();
        await using var _ = e;
        var invoiceId = await e.Draft(6m, 10m);
        await e.Sales.PostAsync(invoiceId, new PostSalesOptions());
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId)).Lines.Single().Id;
        var svc = SalesReturnTests.Service(e);

        // sold 6, return 5 + 5 on the same source line: refused
        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 5m, null),
             new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 5m, null)]));

        await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع")));

        // 5 + 1 = 6 fits exactly
        var okId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 5m, null),
             new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 1m, null)]));
        await svc.PostAsync(okId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع"));

        // and nothing remains after that
        var overId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 1m, null)]));
        await Should.ThrowAsync<DomainException>(() =>
            svc.PostAsync(overId, new PostReturnOptions(RefundMethod.CreditBalance, "مرتجع")));
    }

    [Fact]
    public async Task DEF_93_voiding_a_cash_refund_return_voids_its_voucher_atomically()
    {
        var e = await SalesPostingTests.Env.CreateAsync();
        await using var _ = e;
        var method = await e.Catalog.CreatePaymentMethodAsync("نقدي");
        var invoiceId = await e.Draft(4m, 75m);
        await e.Sales.PostAsync(invoiceId, new PostSalesOptions(FullCashPayment: true, PaymentMethodId: method));
        var lineId = (await e.Ctx.SalesInvoices.Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId)).Lines.Single().Id;
        var svc = SalesReturnTests.Service(e);

        var retId = await svc.CreateDraftAsync(new CreateSalesReturnInput(
            new DateOnly(2026, 11, 27), e.Customer, null, invoiceId, null,
            [new SalesReturnLineInput(lineId, e.Product, e.ProductUnit, 4m, null)]));
        await svc.PostAsync(retId, new PostReturnOptions(RefundMethod.CashRefund, "مرتجع", method));
        var voucherId = (await e.Ctx.SalesReturns.SingleAsync(r => r.Id == retId)).RefundPaymentId!.Value;

        // blank reason: refused, and the voucher is untouched
        await Should.ThrowAsync<DomainException>(() => svc.VoidAsync(retId, " "));
        (await e.Ctx.PartyPayments.SingleAsync(p => p.Id == voucherId)).Status.ShouldBe(DocumentStatus.Posted);

        // one reason voids both, audit links them
        await svc.VoidAsync(retId, "إلغاء بالخطأ");
        (await e.Ctx.SalesReturns.SingleAsync(r => r.Id == retId)).Status.ShouldBe(DocumentStatus.Voided);
        var voucher = await e.Ctx.PartyPayments.SingleAsync(p => p.Id == voucherId);
        voucher.Status.ShouldBe(DocumentStatus.Voided);
        voucher.VoidReason.ShouldBe("إلغاء بالخطأ");
        var audit = await e.Ctx.AuditLogs.SingleAsync(a => a.Action == "SalesReturn.Void" && a.DocumentId == retId);
        audit.LinkedDocumentIds.ShouldBe(voucherId.ToString());
    }
}
