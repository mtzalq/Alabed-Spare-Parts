using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Composition;

/// <summary>Adapter from the screen to SalesInvoiceService. One DI scope (one DbContext) per call.</summary>
public sealed class ScopedSalesInvoiceGateway(IServiceScopeFactory scopes) : ISalesInvoiceGateway
{
    public async Task<PriceSuggestion?> SuggestPriceAsync(Guid productUnitId, Guid? customerId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().SuggestPriceAsync(productUnitId, customerId, ct); }

    public async Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        input = input with { WarehouseId = await MainWarehouse.RequireAsync(s.ServiceProvider, input.WarehouseId, ct) };
        // SAL-15: no customer picked = the walk-in cash customer.
        if (input.CustomerId is null)
            input = input with { CustomerId = await s.ServiceProvider.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct) };
        // INV-01: with stock tracking on, sales leave the main warehouse.
        if (input.WarehouseId is null && await s.ServiceProvider.GetRequiredService<SettingsService>().TrackInventoryAsync(ct))
            input = input with { WarehouseId = await MainWarehouse.RequireAsync(s.ServiceProvider, null, ct) };
        return await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().CreateDraftAsync(input, ct);
    }

    public Task<(bool Ok, decimal OnHand, string? Message)> CheckCanSellAsync(Guid productId, decimal quantity = 0m, decimal conversionFactor = 1m, CancellationToken ct = default)
        => CheckWarehouseAsync(null, productId, quantity, conversionFactor, ct);

    public async Task<(bool Ok, decimal OnHand, string? Message)> CheckWarehouseAsync(Guid? warehouseId, Guid productId, decimal quantity = 0m, decimal conversionFactor = 1m, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        Guid warehouse;
        try { warehouse = await MainWarehouse.RequireAsync(s.ServiceProvider, warehouseId, ct); }
        catch (Alabed.Domain.Common.DomainException ex) { return (false, 0m, ex.Message); }   // no main chosen: a plain refusal, not a crash
        var check = await s.ServiceProvider.GetRequiredService<InventoryService>().CheckCanSellAsync(
            productId, warehouse, quantity, conversionFactor, ct);
        return (check.Ok, check.OnHand, check.Message);
    }

    public async Task<Alabed.Domain.Common.Money?> GetCustomerBalanceAsync(Guid customerId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return await s.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(customerId, ct);
    }

    public async Task<IReadOnlyList<CustomerBriefRow>> CustomerBriefAsync(Guid customerId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().GetCustomerInvoiceBriefAsync(customerId, 10, ct);
        return rows.Select(r => new CustomerBriefRow(r.InvoiceId, r.Number, r.Date, r.Time, r.ItemCount, r.Total)).ToList();
    }

    /// <summary>E: rebuilds the print model of a posted invoice from its stored snapshots (GEN-04: old invoices never change).</summary>
    /// <summary>The stored invoice as a print model, with "معدّلة (تعديل رقم N)" in the footer once it has been edited (backend GetRevisionLabelAsync; null before the first edit).</summary>
    public async Task<Alabed.Printing.InvoicePrintModel?> BuildPostedPrintModelAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var model = await BuildPostedPrintModelCoreAsync(invoiceId, ct);
        if (model is null) return null;
        using var s = scopes.CreateScope();
        var label = await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().GetRevisionLabelAsync(invoiceId, ct);
        return label is null ? model : model with { RevisionLabel = label };
    }

    private async Task<Alabed.Printing.InvoicePrintModel?> BuildPostedPrintModelCoreAsync(Guid invoiceId, CancellationToken ct)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var inv = await sp.GetRequiredService<Alabed.Application.Abstractions.ISalesInvoiceRepository>().GetWithLinesAsync(invoiceId, ct);
        if (inv is null || inv.Number is null) return null;   // drafts are not reachable from the brief
        var settings = await sp.GetRequiredService<Alabed.Presentation.Core.Settings.IPrintSettingsStore>().LoadAsync(ct);
        var customer = "عميل نقدي";
        if (inv.CustomerId is { } cid && await sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetPartyAsync(cid, ct) is { } party)
            customer = party.Name;
        var voided = inv.Status == Alabed.Domain.Common.DocumentStatus.Voided;   // canceled: title + footer with the recorded reason, read-only
        var paid = inv.PaidAmount;
        // Stage 6 (D3): the remaining on the printed invoice comes from InvoiceBalances - total minus allocations
        // minus linked returns - the same number the statement, the aging and the screen show.
        var remaining = await sp.GetRequiredService<InvoiceBalances>().RemainingAsync(
            Alabed.Domain.Common.DocumentKind.SalesInvoice, invoiceId, ct);
        // What came back on this invoice, shown as its own line so the customer can see where the difference went.
        var returnedTotal = (await sp.GetRequiredService<Alabed.Application.Abstractions.ISalesReturnRepository>().ListPostedAsync(null, ct))
            .Where(r => r.SalesInvoiceId == invoiceId).Aggregate(Alabed.Domain.Common.Money.Zero, (sum, r) => sum + r.Total);
        var type = remaining.Piastres <= 0 ? "نقدي" : paid.Piastres > 0 ? "آجل جزئي" : "آجل";
        var time = DocumentTime.ToLocal(inv.Date, inv.TimeUtc);
        var subtotal = inv.Lines.Aggregate(Alabed.Domain.Common.Money.Zero, (a, l) => a + l.LineTotal);   // like the live print: after line discounts, before the invoice discount
        return new Alabed.Printing.InvoicePrintModel(
            settings.ShopName, settings.Details, voided ? "فاتورة بيع ملغية" : "فاتورة بيع", inv.Number, Alabed.Presentation.Core.Common.AppFormat.Date(inv.Date), customer, type,
            inv.Lines.Select(l => new Alabed.Printing.PrintLine(l.ProductName, l.UnitName ?? "", Alabed.Presentation.Core.Sales.Fmt.Qty(l.Quantity),
                Alabed.Presentation.Core.Sales.Fmt.Money(l.UnitPrice),
                l.DiscountAmount.Piastres > 0
                    ? l.DiscountKind == Alabed.Domain.Common.DiscountKind.Percentage
                        ? Alabed.Presentation.Core.Sales.Fmt.Percent(l.DiscountValue) + "%"   // same shape as the live print
                        : Alabed.Presentation.Core.Sales.Fmt.Money(l.DiscountAmount)
                    : "-",
                Alabed.Presentation.Core.Sales.Fmt.Money(l.LineTotal))).ToList(),
            Alabed.Presentation.Core.Sales.Fmt.Money(subtotal), Alabed.Presentation.Core.Sales.Fmt.Money(inv.DiscountAmount),
            Alabed.Presentation.Core.Sales.Fmt.Money(inv.Total), Alabed.Presentation.Core.Sales.Fmt.Money(paid), Alabed.Presentation.Core.Sales.Fmt.Money(remaining),
            Alabed.Printing.Tafqeet.Amount((remaining.IsZero ? inv.Total : remaining).Piastres),   // the words describe the figure the customer owes, never the gross total
            Received: inv.ReceivedAmount is { } ra ? Alabed.Presentation.Core.Sales.Fmt.Money(ra) : null,   // only what was persisted; never reconstructed
            Change: inv.ChangeGiven is { } cg ? Alabed.Presentation.Core.Sales.Fmt.Money(cg) : null,
            ShowDiscountColumn: inv.Lines.Any(l => l.DiscountAmount.Piastres > 0) || inv.DiscountAmount.Piastres > 0,
            FooterNote: voided ? (string.IsNullOrWhiteSpace(inv.VoidReason) ? "فاتورة ملغية" : $"فاتورة ملغية · {inv.VoidReason}") : null,
            Returns: returnedTotal.IsZero ? null : Alabed.Presentation.Core.Sales.Fmt.Money(returnedTotal),
            FileStamp: inv.Date.ToDateTime(time ?? TimeOnly.MinValue));
    }

    public async Task<IReadOnlyList<DraftBrief>> ListDraftsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().ListDraftsAsync(ct);
        return rows.Select(r => new DraftBrief(r.Id, r.Date, r.CreatedAt, r.PartyName ?? "عميل نقدي", r.LineCount, r.Total)).ToList();
    }

    public async Task<DraftDetail> GetDraftAsync(Guid id, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var inv = await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().GetDraftAsync(id, ct);
        var catalog = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        var party = inv.CustomerId is { } c ? await catalog.GetPartyAsync(c, ct) : null;
        var isCash = party is null || party.Name == CatalogService.CashCustomerName;
        return new DraftDetail(inv.Id, inv.Date, isCash ? null : inv.CustomerId, isCash ? "" : party!.Name,
            inv.DiscountKind == Alabed.Domain.Common.DiscountKind.Percentage ? inv.DiscountValue : 0,
            inv.Lines.OrderBy(l => l.LineNo).Select(l => new DraftLineData(l.ProductId, l.ProductUnitId, l.ProductName, l.Quantity, l.UnitPrice,
                l.DiscountKind == Alabed.Domain.Common.DiscountKind.Percentage ? l.DiscountValue : 0)).ToList(),
            inv.DiscountKind == Alabed.Domain.Common.DiscountKind.Amount ? inv.DiscountValue : 0, inv.TimeUtc, inv.WarehouseId);
    }

    public async Task<Guid> UpdateDraftAsync(Guid id, CreateSalesInvoiceInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var stored = await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().GetDraftAsync(id, ct);
        input = input with { WarehouseId = input.WarehouseId ?? stored.WarehouseId ?? throw new Alabed.Domain.Common.DomainException(MainWarehouse.MissingDocumentMessage) };
        if (input.CustomerId is null)
            input = input with { CustomerId = await s.ServiceProvider.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct) };
        if (input.WarehouseId is null && await s.ServiceProvider.GetRequiredService<SettingsService>().TrackInventoryAsync(ct))
            input = input with { WarehouseId = await MainWarehouse.RequireAsync(s.ServiceProvider, null, ct) };
        return await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().UpdateDraftAsync(id, input, ct);
    }

    public async Task DeleteDraftAsync(Guid id, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().DeleteDraftAsync(id, ct); }

    public async Task<IReadOnlyList<Alabed.Presentation.Core.Returns.PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).Select(m => new Alabed.Presentation.Core.Returns.PaymentMethodOption(m.Id, m.Name, m.IsCash)).ToList();
    }

    public async Task<PostResult> PostAsync(Guid invoiceId, PostSalesOptions options, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().PostAsync(invoiceId, options, ct); }

    /// <summary>Stage 9 (D1): money allocated to this invoice - the void dialog uses it to say what happens to it.</summary>
    public async Task<bool> HasPaymentsAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var allocated = await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.IPartyPaymentRepository>()
            .GetAllocatedTotalAsync(Alabed.Domain.Common.DocumentKind.SalesInvoice, invoiceId, ct);
        return allocated.Piastres > 0;
    }

    /// <summary>Stage 9 (D1): void an invoice that may share a receipt with other invoices. The backend reverses this
    /// invoice's allocation only; the voucher stays posted, other invoices keep their allocations and whatever is
    /// left becomes the party's unallocated credit.</summary>
    public async Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().VoidInvoiceWithPaymentsAsync(invoiceId, reason, ct); }

    public async Task<Alabed.Application.BatchPick?> SuggestBatchAsync(Guid productId, Guid warehouseId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceService>().SuggestBatchAsync(productId, warehouseId, ct); }

    public async Task<(Alabed.Domain.Common.Money Previous, Alabed.Domain.Common.Money After)?> GetBalanceNoteAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var inv = await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ISalesInvoiceRepository>().GetWithLinesAsync(invoiceId, ct);
        if (inv?.CustomerId is not { } customerId) return null;
        if (customerId == await s.ServiceProvider.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct)) return null;
        var note = await s.ServiceProvider.GetRequiredService<PartyLedgerService>().GetDocumentBalanceNoteAsync(customerId, invoiceId, ct);
        return (note.PreviousBalance, note.BalanceAfter);
    }

    public async Task<(Alabed.Domain.Common.Money Credit, Alabed.Domain.Common.Money Outstanding)?> GetCreditOfferAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var inv = await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ISalesInvoiceRepository>().GetWithLinesAsync(invoiceId, ct);
        if (inv?.CustomerId is not { } customerId) return null;
        if (customerId == await s.ServiceProvider.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct)) return null;
        var credit = await s.ServiceProvider.GetRequiredService<PaymentService>().GetUnallocatedCreditAsync(customerId, Alabed.Domain.Common.PaymentDirection.Receipt, ct);
        var remaining = await s.ServiceProvider.GetRequiredService<InvoiceBalances>().RemainingAsync(
            Alabed.Domain.Common.DocumentKind.SalesInvoice, invoiceId, ct);
        return (credit, remaining);
    }

    public async Task<Alabed.Domain.Common.Money> ApplyCreditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var inv = await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ISalesInvoiceRepository>().GetWithLinesAsync(invoiceId, ct)
            ?? throw new Alabed.Domain.Common.DomainException("الفاتورة مش موجودة.");
        return await s.ServiceProvider.GetRequiredService<PaymentService>().ApplyCreditAsync(inv.CustomerId!.Value, Alabed.Domain.Common.DocumentKind.SalesInvoice, invoiceId, ct);
    }

    public async Task<Alabed.Domain.Common.Money?> GetInstallmentBasisAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var inv = await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ISalesInvoiceRepository>().GetWithLinesAsync(invoiceId, ct);
        if (inv?.CustomerId is not { } customerId) return null;
        if (customerId == await s.ServiceProvider.GetRequiredService<CatalogService>().GetOrCreateCashCustomerAsync(ct)) return null;
        // Stage 6 (D3): the basis is what is still owed, so a schedule sums to the invoice minus what came back,
        // and an invoice that came back in full refuses a schedule instead of asking for the money again.
        var remaining = await s.ServiceProvider.GetRequiredService<InvoiceBalances>().RemainingAsync(
            Alabed.Domain.Common.DocumentKind.SalesInvoice, invoiceId, ct);
        if (remaining.Piastres <= 0) return null;
        return remaining;
    }

    public async Task SetInstallmentsAsync(Guid invoiceId, IReadOnlyList<(DateOnly Due, Alabed.Domain.Common.Money Amount)> items, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        await s.ServiceProvider.GetRequiredService<InstallmentService>().SetScheduleAsync(invoiceId,
            items.Select(i => new InstallmentInput(i.Due, i.Amount.ToPounds())).ToList(), ct);
    }

    // ---- posted-invoice edit with revisions ----
    public async Task<EditEligibility> CanEditAsync(Guid invoiceId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().CanEditAsync(invoiceId, ct); }

    public async Task<PostedForEditData> LoadPostedForEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var r = await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().LoadPostedSalesInvoiceForEditAsync(invoiceId, ct);
        var inv = r.Invoice;
        var catalog = s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
        var party = inv.CustomerId is { } c ? await catalog.GetPartyAsync(c, ct) : null;
        var isCash = party is null || party.Name == CatalogService.CashCustomerName;
        var ordered = inv.Lines.OrderBy(l => l.LineNo).ToList();
        var detail = new DraftDetail(inv.Id, inv.Date, isCash ? null : inv.CustomerId, isCash ? "" : party!.Name,
            inv.DiscountKind == Alabed.Domain.Common.DiscountKind.Percentage ? inv.DiscountValue : 0,
            ordered.Select(l => new DraftLineData(l.ProductId, l.ProductUnitId, l.ProductName, l.Quantity, l.UnitPrice,
                l.DiscountKind == Alabed.Domain.Common.DiscountKind.Percentage ? l.DiscountValue : 0)).ToList(),
            inv.DiscountKind == Alabed.Domain.Common.DiscountKind.Amount ? inv.DiscountValue : 0, inv.TimeUtc, inv.WarehouseId);
        var amountLine = ordered.Any(l => l.DiscountKind == Alabed.Domain.Common.DiscountKind.Amount);
        return new PostedForEditData(inv.Id, inv.Number ?? "", r.CurrentRevision, r.Eligibility, detail, ordered.Select(l => l.Id).ToList(),
            inv.PriceListId, inv.DueDate, inv.Notes, amountLine, isCash ? inv.CustomerId : null, inv.PaidAmount);
    }

    public async Task<DateTime?> GetEditMarkAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var mark = await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().GetEditMarkAsync(invoiceId, ct);
        return mark?.LastEditedAtUtc;
    }

    public async Task<PostedEditOutcome> EditPostedAsync(Guid invoiceId, EditPostedSalesInput input, string reason, int expectedRevision, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().EditPostedSalesInvoiceAsync(invoiceId, input, reason, expectedRevision, ct); }

    public async Task<IReadOnlyList<InvoiceRevisionSummary>> ListRevisionsAsync(Guid invoiceId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().ListRevisionsAsync(invoiceId, ct); }

    public async Task<InvoiceRevisionDiff> GetRevisionDiffAsync(Guid invoiceId, int revisionNo, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SalesInvoiceEditService>().GetRevisionDiffAsync(invoiceId, revisionNo, ct); }
}
