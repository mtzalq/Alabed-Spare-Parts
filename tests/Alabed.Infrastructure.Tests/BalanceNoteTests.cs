using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// BalanceNote for the print footer: previous balance and balance after a posted invoice.
public class BalanceNoteTests
{
    [Fact]
    public async Task Previous_and_after_balances_around_a_posted_invoice()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        // opening credit 100, then an invoice of 250: before = -100, after = 150
        await e.Catalog.AddPartyOpeningBalanceAsync(e.Customer, 100m, BalanceSide.Credit, new DateOnly(2026, 11, 1));
        var invoiceId = await e.Draft(10m, 25m);
        await e.Sales.PostAsync(invoiceId, new PostSalesOptions());

        var ledger = new PartyLedgerService(
            new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new PurchaseInvoiceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx));

        var note = await ledger.GetDocumentBalanceNoteAsync(e.Customer, invoiceId);
        note.PreviousBalance.Piastres.ShouldBe(-10000);
        note.BalanceAfter.Piastres.ShouldBe(15000);
    }

    [Fact]
    public async Task Unknown_document_throws()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync();
        var ledger = new PartyLedgerService(
            new CatalogRepository(e.Ctx), new SalesInvoiceRepository(e.Ctx),
            new PurchaseInvoiceRepository(e.Ctx), new PartyPaymentRepository(e.Ctx));
        await Should.ThrowAsync<Alabed.Domain.Common.DomainException>(() =>
            ledger.GetDocumentBalanceNoteAsync(e.Customer, Guid.NewGuid()));
    }
}
