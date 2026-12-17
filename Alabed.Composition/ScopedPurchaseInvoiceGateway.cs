using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Presentation.Core.Purchases;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Composition;

public sealed class ScopedPurchaseInvoiceGateway(IServiceScopeFactory scopes) : IPurchaseInvoiceGateway
{
    public async Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().VoidAsync(invoiceId, reason, ct); }

    /// <summary>C2 purchase side: void the invoice together with the supplier payments allocated to it.</summary>
    public async Task VoidInvoiceWithPaymentsAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().VoidInvoiceWithPaymentsAsync(invoiceId, reason, ct); }

    /// <summary>The supplier's ledger balance from the real ledger (PartyLedgerService).</summary>
    public async Task<Alabed.Domain.Common.Money?> GetSupplierBalanceAsync(Guid supplierId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(supplierId, ct); }

    /// <summary>E (purchases): the supplier's latest posted purchase invoices (backend v36c).</summary>
    public async Task<IReadOnlyList<SupplierBriefRow>> SupplierBriefAsync(Guid supplierId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().GetSupplierInvoiceBriefAsync(supplierId, 10, ct);
        return rows.Select(r => new SupplierBriefRow(r.InvoiceId, r.Number, r.Date, r.Time, r.ItemCount, r.Total)).ToList();
    }

    /// <summary>E (purchases): rebuilds the print model of a posted purchase invoice from its stored snapshots (GEN-04).
    /// Purchases carry no received/change; PaidAmount is the persisted truth.</summary>
    /// <summary>The stored invoice as a print model, with the revision label in the footer once it has been edited (backend GetRevisionLabelAsync; null before the first edit).</summary>
    public async Task<Alabed.Printing.InvoicePrintModel?> BuildPostedPrintModelAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var model = await BuildPostedPrintModelCoreAsync(invoiceId, ct);
        if (model is null) return null;
        using var s = scopes.CreateScope();
        var label = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().GetRevisionLabelAsync(invoiceId, ct);
        return label is null ? model : model with { RevisionLabel = label };
    }

    private async Task<Alabed.Printing.InvoicePrintModel?> BuildPostedPrintModelCoreAsync(Guid invoiceId, CancellationToken ct)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var inv = await sp.GetRequiredService<PurchaseInvoiceService>().GetPostedForPreviewAsync(invoiceId, ct);
        if (inv is null) return null;   // drafts and unknown ids are not previewable; a voided purchase keeps its stored snapshot (v36e)
        var settings = await sp.GetRequiredService<Alabed.Presentation.Core.Settings.IPrintSettingsStore>().LoadAsync(ct);
        var supplier = "مورد";
        if (inv.SupplierId is { } sid && await sp.GetRequiredService<ICatalogRepository>().GetPartyAsync(sid, ct) is { } party)
            supplier = party.Name;
        var voided = inv.Status == Alabed.Domain.Common.DocumentStatus.Voided;   // read-only canceled marking: in the title and the footer, so print keeps it
        var grand = inv.GrandTotal;   // Total + OtherCharges
        var paid = inv.PaidAmount;
        // Stage 6 (D3): remaining = InvoiceBalances (total minus allocations minus linked purchase returns), the
        // same number the aging and the statement count.
        var remaining = await sp.GetRequiredService<InvoiceBalances>().RemainingAsync(
            Alabed.Domain.Common.DocumentKind.PurchaseInvoice, invoiceId, ct);
        // What came back on this purchase, shown as its own line (same reason as the sales sheet).
        var returnedTotal = (await sp.GetRequiredService<Alabed.Application.Abstractions.IPurchaseReturnRepository>().ListPostedAsync(null, ct))
            .Where(r => r.PurchaseInvoiceId == invoiceId).Aggregate(Alabed.Domain.Common.Money.Zero, (sum, r) => sum + r.Total);
        var type = remaining.Piastres <= 0 ? "نقدي" : paid.Piastres > 0 ? "آجل جزئي" : "آجل";
        var time = DocumentTime.ToLocal(inv.Date, inv.TimeUtc);
        var subtotal = inv.Lines.Aggregate(Alabed.Domain.Common.Money.Zero, (a, l) => a + l.LineTotal);
        return new Alabed.Printing.InvoicePrintModel(
            settings.ShopName, settings.Details, voided ? "فاتورة شراء ملغية" : "فاتورة شراء", inv.Number, Alabed.Presentation.Core.Common.AppFormat.Date(inv.Date), supplier, type,
            inv.Lines.Select(l => new Alabed.Printing.PrintLine(l.ProductName, l.UnitName ?? "", Alabed.Presentation.Core.Sales.Fmt.Qty(l.Quantity),
                Alabed.Presentation.Core.Sales.Fmt.Money(l.UnitCost),
                l.DiscountAmount.Piastres > 0
                    ? l.DiscountKind == Alabed.Domain.Common.DiscountKind.Percentage
                        ? Alabed.Presentation.Core.Sales.Fmt.Percent(l.DiscountValue) + "%"   // stored percentage, same shape as sales
                        : Alabed.Presentation.Core.Sales.Fmt.Money(l.DiscountAmount)
                    : "-",
                Alabed.Presentation.Core.Sales.Fmt.Money(l.LineTotal))).ToList(),
            Alabed.Presentation.Core.Sales.Fmt.Money(subtotal),
            Alabed.Presentation.Core.Sales.Fmt.Money(inv.DiscountAmount),
            Alabed.Presentation.Core.Sales.Fmt.Money(grand), Alabed.Presentation.Core.Sales.Fmt.Money(paid), Alabed.Presentation.Core.Sales.Fmt.Money(remaining),
            Alabed.Printing.Tafqeet.Amount((remaining.IsZero ? grand : remaining).Piastres),   // the words describe the figure still owed
            ShowDiscountColumn: inv.Lines.Any(l => l.DiscountAmount.Piastres > 0) || inv.DiscountAmount.Piastres > 0,
            FooterNote: voided ? (string.IsNullOrWhiteSpace(inv.VoidReason) ? "فاتورة ملغية" : $"فاتورة ملغية · {inv.VoidReason}") : null,
            FileStamp: inv.Date.ToDateTime(time ?? TimeOnly.MinValue),
            OtherCharges: inv.OtherCharges.Piastres > 0 ? Alabed.Presentation.Core.Sales.Fmt.Money(inv.OtherCharges) : null,
            PartyLabel: "المورد",
            Returns: returnedTotal.IsZero ? null : Alabed.Presentation.Core.Sales.Fmt.Money(returnedTotal));
    }

    public async Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).Select(m => new PaymentMethodOption(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    public async Task<PurchasePosted> PostAsync(CreatePurchaseInvoiceInput input, decimal paidPounds, Guid? paymentMethodId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        // INV-01: with stock tracking on, purchases go into the main warehouse.
        if (input.WarehouseId is null && await sp.GetRequiredService<SettingsService>().TrackInventoryAsync(ct))
            input = input with { WarehouseId = await MainWarehouse.RequireAsync(sp, null, ct) };
        var svc = sp.GetRequiredService<PurchaseInvoiceService>();
        var id = await svc.CreateDraftAsync(input, ct);
        var result = await svc.PostAsync(id, ct);
        string? problem = null;
        if (paidPounds > 0 && paymentMethodId is { } method)
        {
            try
            {
                await sp.GetRequiredService<PaymentService>().CreateAsync(input.Date, input.SupplierId, Alabed.Domain.Common.PaymentDirection.Disbursement, paidPounds, method,
                    [new AllocationInput(Alabed.Domain.Common.DocumentKind.PurchaseInvoice, id, paidPounds)], null, ct, time: input.Time);
            }
            catch (Alabed.Domain.Common.DomainException ex) { problem = ReturnsText.Arabic(ex.Message); }
        }
        return new PurchasePosted(id, result.Number, problem);
    }

    private static async Task<CreatePurchaseInvoiceInput> WithWarehouseAsync(IServiceProvider sp, CreatePurchaseInvoiceInput input, CancellationToken ct)
    {
        if (input.WarehouseId is null && await sp.GetRequiredService<SettingsService>().TrackInventoryAsync(ct))
            input = input with { WarehouseId = await MainWarehouse.RequireAsync(sp, null, ct) };
        return input;
    }

    public async Task<Guid> SaveDraftAsync(CreatePurchaseInvoiceInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        input = await WithWarehouseAsync(s.ServiceProvider, input, ct);
        return await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().CreateDraftAsync(input, ct);
    }

    public async Task<Guid> UpdateDraftAsync(Guid id, CreatePurchaseInvoiceInput input, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var stored = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().GetDraftAsync(id, ct);
        input = input with { WarehouseId = input.WarehouseId ?? stored.WarehouseId ?? throw new Alabed.Domain.Common.DomainException(MainWarehouse.MissingDocumentMessage) };
        input = await WithWarehouseAsync(s.ServiceProvider, input, ct);
        return await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().UpdateDraftAsync(id, input, ct);
    }

    public async Task<IReadOnlyList<PurchaseDraftBrief>> ListDraftsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var rows = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().ListDraftsAsync(ct);
        return rows.Select(r => new PurchaseDraftBrief(r.Id, r.Date, r.CreatedAt, r.PartyName ?? "من غير مورد", r.LineCount, r.Total)).ToList();
    }

    public async Task<PurchaseDraftDetail> GetDraftAsync(Guid id, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var inv = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().GetDraftAsync(id, ct);
        var party = inv.SupplierId is { } sid ? await s.ServiceProvider.GetRequiredService<ICatalogRepository>().GetPartyAsync(sid, ct) : null;
        return new PurchaseDraftDetail(inv.Id, inv.Date, inv.SupplierId ?? Guid.Empty, party?.Name ?? "", inv.SupplierInvoiceNumber ?? "", inv.Notes ?? "", inv.OtherCharges,
            inv.Lines.OrderBy(l => l.LineNo).Select(l => new DraftLineData(l.ProductId, l.ProductUnitId, l.ProductName, l.Quantity, l.UnitCost, 0)).ToList(), inv.TimeUtc, inv.WarehouseId);
    }

    public async Task DeleteDraftAsync(Guid id, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().DeleteDraftAsync(id, ct); }

    public async Task<PurchasePosted> PostDraftAsync(Guid draftId, CreatePurchaseInvoiceInput input, decimal paidPounds, Guid? paymentMethodId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var stored = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>().GetDraftAsync(draftId, ct);
        input = input with { WarehouseId = input.WarehouseId ?? stored.WarehouseId ?? throw new Alabed.Domain.Common.DomainException(MainWarehouse.MissingDocumentMessage) };
        input = await WithWarehouseAsync(sp, input, ct);
        var svc = sp.GetRequiredService<PurchaseInvoiceService>();
        await svc.UpdateDraftAsync(draftId, input, ct);
        var result = await svc.PostAsync(draftId, ct);
        string? problem = null;
        if (paidPounds > 0 && paymentMethodId is { } method)
        {
            try
            {
                await sp.GetRequiredService<PaymentService>().CreateAsync(input.Date, input.SupplierId, Alabed.Domain.Common.PaymentDirection.Disbursement, paidPounds, method,
                    [new AllocationInput(Alabed.Domain.Common.DocumentKind.PurchaseInvoice, draftId, paidPounds)], null, ct, time: input.Time);
            }
            catch (Alabed.Domain.Common.DomainException ex) { problem = ReturnsText.Arabic(ex.Message); }
        }
        return new PurchasePosted(draftId, result.Number, problem);
    }

    // ---- posted-invoice edit with revisions ----
    public async Task<EditEligibility> CanEditAsync(Guid invoiceId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().CanEditAsync(invoiceId, ct); }

    public async Task<PostedPurchaseForEditData> LoadPostedForEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var r = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().LoadPostedPurchaseInvoiceForEditAsync(invoiceId, ct);
        var inv = r.Invoice;
        var catalog = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
        var supplier = inv.SupplierId is { } sid ? await catalog.GetPartyAsync(sid, ct) : null;
        var lines = inv.Lines.OrderBy(l => l.LineNo).Select(l => new PostedPurchaseLineData(l.Id, l.ProductId, l.ProductUnitId, l.ProductName, l.UnitName ?? "", l.Quantity, l.UnitCost,
            l.DiscountKind, l.DiscountValue, l.Description, l.BatchNo, l.ExpiryDate)).ToList();
        return new PostedPurchaseForEditData(inv.Id, inv.Number ?? "", r.CurrentRevision, r.Eligibility, inv.Date, inv.TimeUtc, inv.SupplierId ?? Guid.Empty, supplier?.Name ?? "",
            inv.SupplierInvoiceNumber ?? "", inv.Notes ?? "", inv.OtherCharges, inv.DueDate, inv.WarehouseId, inv.DiscountKind, inv.DiscountValue, lines, inv.PaidAmount);
    }

    public async Task<DateTime?> GetEditMarkAsync(Guid invoiceId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var mark = await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().GetEditMarkAsync(invoiceId, ct);
        return mark?.LastEditedAtUtc;
    }

    public async Task<PostedEditOutcome> EditPostedAsync(Guid invoiceId, EditPostedPurchaseInput input, string reason, int expectedRevision, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().EditPostedPurchaseInvoiceAsync(invoiceId, input, reason, expectedRevision, ct); }

    public async Task<IReadOnlyList<InvoiceRevisionSummary>> ListRevisionsAsync(Guid invoiceId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().ListRevisionsAsync(invoiceId, ct); }

    public async Task<InvoiceRevisionDiff> GetRevisionDiffAsync(Guid invoiceId, int revisionNo, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<PurchaseInvoiceEditService>().GetRevisionDiffAsync(invoiceId, revisionNo, ct); }
}
