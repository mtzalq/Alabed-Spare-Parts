using Alabed.Domain.Services;
using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Stock;

namespace Alabed.Application.Services;

/// <summary>
/// Purchase invoice use cases: posting updates stock with incoming movements at actual cost
/// (weighted average recovers via replay, PO-03), creates/updates batches for tracked
/// products (PO-01), void reverses at the original cost (PO-21, T-INV-05b).
/// </summary>
public class PurchaseInvoiceService(
    IPurchaseInvoiceRepository invoices,
    ICatalogRepository catalog,
    IStockRepository stock,
    IDocumentSequenceRepository sequences,
    ISettingsRepository settingsRepo,
    IUnitOfWork uow,
    ISystemClock clock,
    IPurchaseReturnRepository? purchaseReturns = null,
    IPartyPaymentRepository? payments = null)
{
    private readonly SettingsService _settings = new(settingsRepo);
    private readonly BusinessDateService business = new(clock, settingsRepo);

    public async Task<Guid> CreateDraftAsync(CreatePurchaseInvoiceInput input, CancellationToken ct = default)
    {
        InputGuards.GuardNotes(input.Notes);
        InputGuards.GuardHeaderDiscount(input.InvoiceDiscountKind, input.InvoiceDiscountValue, "خصم الفاتورة");
        InputGuards.RequireNonNegativePounds(input.OtherCharges, "المصاريف الإضافية");
        foreach (var line in input.Lines)
            InputGuards.GuardInvoiceLine(line.Quantity, line.UnitPrice, line.DiscountKind, line.DiscountValue,
                "سطر فاتورة الشراء");

        var invoice = new PurchaseInvoice(
            input.Date, input.SupplierId, input.SupplierInvoiceNumber,
            input.WarehouseId, input.DueDate, input.Notes, clock.UtcNow,
            DocumentTime.ToUtc(input.Date, input.Time, clock.UtcNow, await business.ZoneAsync(ct)));

        foreach (var line in input.Lines)
            await AddLineInternalAsync(invoice, line, ct);

        invoice.SetDiscount(input.InvoiceDiscountKind, ToDiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue));
        if (input.OtherCharges != 0m)
            invoice.SetOtherCharges(Money.FromPounds(input.OtherCharges));

        await invoices.AddAsync(invoice, ct);
        await uow.SaveChangesAsync(ct);
        return invoice.Id;
    }

    public async Task<PostResult> PostAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");

        var trackInventory = await _settings.TrackInventoryAsync(ct);

        if (trackInventory && invoice.WarehouseId is null)
        {
            throw new DomainException("فاتورة الشراء من غير مخزن محدد. اختار المخزن من المستند الأول وبعدين رحّله. النظام مش بيختار مخزن لوحده.");
        }

        var number = await sequences.NextNumberAsync(DocumentKind.PurchaseInvoice, ct);
        invoice.Post(number.ToString(), clock.UtcNow); // throws without supplier (T-PUR-01a)

        if (trackInventory)
        {
            var costs = LineCosts(invoice);
            foreach (var line in invoice.Lines)
            {
                Guid? batchId = null;
                if (!string.IsNullOrWhiteSpace(line.BatchNo))
                {
                    var batch = await stock.FindBatchAsync(line.ProductId, line.BatchNo, ct);
                    if (batch is null)
                    {
                        batch = new StockBatch(line.ProductId, line.BatchNo, line.ExpiryDate, clock.UtcNow);
                        await stock.AddBatchAsync(batch, ct);
                    }
                    else if (line.ExpiryDate is not null && batch.ExpiryDate != line.ExpiryDate)
                    {
                        batch.UpdateExpiry(line.ExpiryDate);
                    }

                    batchId = batch.Id;
                    line.AssignBatch(batch.Id);
                }

                // Review item D: the stamped cost is the line NET of its pro-rata share of the header discount plus its share
                // of other charges (sums exactly to GrandTotal); the unit cost is only the display average of that exact amount.
                var lineCost = costs[invoice.Lines.ToList().IndexOf(line)];
                await stock.AddMovementAsync(new StockMovement(
                    line.ProductId, invoice.WarehouseId!.Value, batchId,
                    line.BaseQuantity, Money.AverageOf(lineCost, line.BaseQuantity),
                    StockMovementType.PurchaseReceipt, DocumentKind.PurchaseInvoice, invoice.Id,
                    clock.UtcNow, clock.UtcNow, costAmount: lineCost, businessDate: invoice.Date, isCancellation: false), ct);
            }
        }

        await uow.SaveChangesAsync(ct);
        return new PostResult(invoice.Number!, []);
    }

    public async Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        await EnsureCanVoidAsync(invoice, requireNoPayments: true, ct);
        await ApplyVoidAsync(invoice, reason, ct);
    }

    /// <summary>
    /// Voids a purchase invoice that already has payments: every allocation this invoice has is removed from its
    /// voucher, the invoice's payment state is reduced by exactly that allocation, and a voucher that existed only
    /// for this invoice is voided with it. Other invoices the same voucher paid, and its unallocated remainder,
    /// stay untouched. Every guard runs BEFORE anything is touched, so a refused void changes nothing.
    /// </summary>
    public async Task VoidInvoiceWithPaymentsAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الإلغاء مطلوب.");

        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (invoice.Status != DocumentStatus.Posted)
            throw new DomainException("لا يمكن إلغاء فاتورة غير مرحلة.");

        // Guards first (returns chain, stock, PO-59 pool): a refused void must leave every allocation in place.
        await EnsureCanVoidAsync(invoice, requireNoPayments: false, ct);

        if (payments is not null && invoice.SupplierId is not null)
        {
            foreach (var summary in await payments.ListPostedAsync(invoice.SupplierId.Value, ct))
            {
                var payment = await payments.GetWithAllocationsAsync(summary.Id, ct);
                if (payment is null || payment.Status != DocumentStatus.Posted)
                    continue;

                // Only THIS invoice's allocations move. Other invoices it paid, and any unallocated
                // remainder, stay exactly as they were.
                var mine = payment.Allocations
                    .Where(a => a.InvoiceKind == DocumentKind.PurchaseInvoice && a.InvoiceId == invoice.Id).ToList();
                if (mine.Count == 0)
                    continue;

                var mineSum = mine.Aggregate(Money.Zero, (sum, a) => sum + a.Amount);
                var createdForThisInvoiceOnly = payment.Allocations.Count == mine.Count && payment.Amount == mineSum;
                foreach (var allocation in mine)
                {
                    payment.RemoveAllocation(allocation.Id);
                    invoice.ApplyPaymentState(invoice.PaidAmount - allocation.Amount);
                }
                if (createdForThisInvoiceOnly)
                    payment.Void(reason.Trim(), clock.UtcNow);
            }
        }

        await ApplyVoidAsync(invoice, reason, ct);
    }

    /// <summary>Every refusal the void can hit, checked before anything is written.</summary>
    private async Task EnsureCanVoidAsync(PurchaseInvoice invoice, bool requireNoPayments, CancellationToken ct)
    {
        if (requireNoPayments && !invoice.PaidAmount.IsZero)
            throw new DomainException(
                "Cannot void an invoice with payments. Unallocate or void its payments first (P-04 flow is a later slice).");

        // Void-chain guard (v24 review): posted purchase returns must be voided first, or their
        // issue movements would be reversed twice and the supplier balance distorted.
        if (purchaseReturns is not null
            && (await purchaseReturns.ListPostedAsync(ct: ct)).Any(r => r.PurchaseInvoiceId == invoice.Id))
            throw new DomainException("لا يمكن إلغاء فاتورة شراء عليها مرتجعات مرحلة. الغي المرتجعات الأول.");

        var trackInventory = await _settings.TrackInventoryAsync(ct);

        // Owner rule: the goods may already be sold; voiding would take the balance below zero.
        // Checked before anything changes.
        if (trackInventory && invoice.WarehouseId is not null && invoice.Status == DocumentStatus.Posted)
        {
            var issueGuard = new StockGuard();
            foreach (var line in invoice.Lines)
                issueGuard.EnsureCanIssue(
                    await stock.GetMovementsAsync(line.ProductId, invoice.WarehouseId.Value, ct),
                    line.ProductId, line.BatchId, line.BaseQuantity, line.ProductName, sale: false);
        }

        // PO-59: refuse when reversing at the ORIGINAL receipt cost would take the pool value below zero
        // (later sales consumed value from cheaper/dearer layers). Checked before anything changes.
        if (trackInventory && invoice.WarehouseId is not null && invoice.Status == DocumentStatus.Posted)
        {
            foreach (var group in invoice.Lines.GroupBy(l => l.ProductId))
            {
                var pool = await stock.GetMovementsAsync(group.Key, invoice.WarehouseId.Value, ct);
                var receipts = pool.Where(m => m.SourceDocType == DocumentKind.PurchaseInvoice && m.SourceDocId == invoice.Id
                    && m.MovementType == StockMovementType.PurchaseReceipt).ToList();
                long removeValue = receipts.Where(m => m.UnitCost is not null)
                    .Sum(m => m.CostAmount?.Piastres ?? m.UnitCost!.Value.Times(m.BaseQuantity).Piastres);
                var removeQty = group.Sum(l => l.BaseQuantity.Thousandths);
                // Review item C: never leave value stranded in an empty pool, and never void a receipt whose
                // goods have already left (sold / transferred / returned): the old COGS would not be restated.
                var ordered = pool.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).ToList();
                var position = StockLedger.Replay(ordered);
                var strands = position.QuantityOnHand.Thousandths - removeQty == 0 && position.RawValue - removeValue != 0;
                var first = receipts.OrderBy(m => m.Date).ThenBy(m => m.CreatedAt).FirstOrDefault();
                var goodsLeft = first is not null && ordered
                    .Where(m => (m.Date, m.CreatedAt).CompareTo((first.Date, first.CreatedAt)) > 0 && m.Id != first.Id
                        && m.MovementType is StockMovementType.SaleIssue or StockMovementType.SaleReturnReceipt
                            or StockMovementType.TransferOut or StockMovementType.TransferIn
                            or StockMovementType.PurchaseReturnIssue or StockMovementType.StockAdjustment
                            or StockMovementType.NegativeBalanceCorrection)
                    .Sum(m => m.BaseQuantity.Thousandths) < 0;
                if (strands || goodsLeft || !StockLedger.CanRemove(pool, removeQty, removeValue))
                    throw new DomainException(
                        "الفاتورة دي مينفعش تتلغي لأن جزء من بضاعتها اتصرف وقيمته دخل في التكلفة. لو البضاعة راجعة للمورد اعمل مرتجع مشتريات، ولو الفاتورة نفسها متسجلة غلط اعمل مرتجع للفاتورة الغلط وسجّل الصح من الأول.");
            }
        }
    }

    /// <summary>Marks the invoice voided and reverses the stock. One save at the end.</summary>
    private async Task ApplyVoidAsync(PurchaseInvoice invoice, string reason, CancellationToken ct)
    {
        var trackInventory = await _settings.TrackInventoryAsync(ct);
        var voidAt = clock.UtcNow;
        invoice.Void(reason, voidAt, await business.DateOfAsync(voidAt, ct));

        if (trackInventory && invoice.WarehouseId is not null)
        {
            // Negative-incoming reversal at the ORIGINAL cost so the weighted average unwinds (T-INV-05b).
            var matchedMovementIds = new HashSet<Guid>();
            foreach (var line in invoice.Lines)
            {
                var originals = await stock.GetMovementsAsync(line.ProductId, invoice.WarehouseId.Value, ct);
                // Per line: earliest original movement not consumed by another same-product line.
                // A posted-edited invoice links its receipts to lines (purchase edit); match by line first, legacy order otherwise.
                var original = originals.FirstOrDefault(m =>
                    m.SourceDocType == DocumentKind.PurchaseInvoice &&
                    m.SourceDocId == invoice.Id &&
                    m.MovementType == StockMovementType.PurchaseReceipt &&
                    m.SourceLineId == line.Id &&
                    !matchedMovementIds.Contains(m.Id))
                    ?? originals.FirstOrDefault(m =>
                    m.SourceDocType == DocumentKind.PurchaseInvoice &&
                    m.SourceDocId == invoice.Id &&
                    m.MovementType == StockMovementType.PurchaseReceipt &&
                    m.SourceLineId is null &&
                    m.BatchId == line.BatchId &&
                    !matchedMovementIds.Contains(m.Id));
                if (original is not null)
                    matchedMovementIds.Add(original.Id);

                // Reverse exactly what the receipts of this line stamped (an edited line has the original plus delta receipts).
                var lineReceipts = originals.Where(m => m.SourceDocType == DocumentKind.PurchaseInvoice && m.SourceDocId == invoice.Id
                    && m.MovementType == StockMovementType.PurchaseReceipt && m.SourceLineId == line.Id).ToList();
                if (lineReceipts.Count == 0 && original is not null) lineReceipts.Add(original);
                Money? reverseAmount = lineReceipts.Count > 0 && lineReceipts.All(m => m.CostAmount is not null)
                    ? -Money.FromPiastres(lineReceipts.Sum(m => m.CostAmount!.Value.Piastres)) : null;
                await stock.AddMovementAsync(new StockMovement(
                    line.ProductId, invoice.WarehouseId.Value, line.BatchId,
                    -line.BaseQuantity, original?.UnitCost,
                    StockMovementType.PurchaseReversal, DocumentKind.PurchaseInvoice, invoice.Id,
                    clock.UtcNow, clock.UtcNow, costAmount: reverseAmount, businessDate: invoice.VoidBusinessDate, isCancellation: true), ct);
            }
        }

        await uow.SaveChangesAsync(ct);
    }

    /// <summary>Exact stock cost per line (invoice line order): line net - header discount share + other-charges share. Sums to GrandTotal.</summary>
    internal static IReadOnlyList<Money> LineCosts(PurchaseInvoice invoice)
    {
        var lines = invoice.Lines.ToList();
        var totals = lines.Select(l => l.LineTotal).ToList();
        var discount = Alabed.Domain.Services.InvoicePricing.DistributeInvoiceDiscount(invoice.DiscountAmount, totals);
        var charges = Alabed.Domain.Services.InvoicePricing.DistributeInvoiceDiscount(invoice.OtherCharges, totals);
        return lines.Select((l, i) => l.LineTotal - discount[i] + charges[i]).ToList();
    }

    /// <summary>Line unit cost converted to the base unit: cost per chosen unit / conversion factor.</summary>
    internal static Money BaseUnitCost(PurchaseInvoiceLine line)
    {
        if (line.Quantity.IsZero)
            return Money.Zero;
        // LineTotal is in the chosen unit's pricing; per base unit = LineTotal / BaseQuantity.
        return Money.AverageOf(line.LineTotal, line.BaseQuantity);
    }

    private async Task AddLineInternalAsync(PurchaseInvoice invoice, InvoiceLineInput line, CancellationToken ct)
    {
        var product = await catalog.GetProductWithUnitsAsync(line.ProductId, ct)
            ?? throw new DomainException($"Product not found: {line.ProductId}");

        var unit = product.Units.FirstOrDefault(u => u.Id == line.ProductUnitId)
            ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");

        if (product.TracksExpiry && string.IsNullOrWhiteSpace(line.BatchNo))
            throw new DomainException(
                $"Batch number and expiry are required for tracked product '{product.Name}' (PO-01).");
        if (unit.IsArchived)
            throw new DomainException($"الوحدة المختارة من '{product.Name}' مؤرشفة ولا تصلح للشراء.");

        AddResolvedLine(invoice, product, unit, line, await UnitNameAsync(unit, ct));
    }

    private readonly Dictionary<Guid, string> _unitNames = new();

    private async Task<string> UnitNameAsync(Domain.Entities.Products.ProductUnit unit, CancellationToken ct)
    {
        if (!_unitNames.TryGetValue(unit.UnitId, out var name))
            _unitNames[unit.UnitId] = name = (await catalog.GetUnitAsync(unit.UnitId, ct))?.Name ?? string.Empty;
        return name;
    }

    private static void AddResolvedLine(
        PurchaseInvoice invoice,
        Domain.Entities.Products.Product product,
        Domain.Entities.Products.ProductUnit unit,
        InvoiceLineInput line,
        string unitName)
    {
        var quantity = Quantity.FromUnits(line.Quantity);
        var added = invoice.AddLine(
            product.Id, unit.Id, product.Name, quantity, quantity.TimesFactor(unit.ConversionFactor),
            Money.FromPounds(line.UnitPrice), line.DiscountKind,
            ToDiscountRaw(line.DiscountKind, line.DiscountValue),
            line.Description, line.BatchNo, line.ExpiryDate);
        added.SetUnitSnapshot(unitName, unit.ConversionFactor);
    }

    // ---- A2 drafts lifecycle: list / reopen / update / delete (DEF-112) ----

    /// <summary>Drafts list rows for the picker, newest first, with supplier name and total.</summary>
    public async Task<IReadOnlyList<DraftInvoiceSummary>> ListDraftsAsync(CancellationToken ct = default)
    {
        var drafts = await invoices.ListDraftsWithLinesAsync(ct);
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        return drafts.Select(i => new DraftInvoiceSummary(
            i.Id, i.Date, i.CreatedAt, i.SupplierId,
            i.SupplierId is { } sid && parties.TryGetValue(sid, out var name) ? name : null,
            i.Lines.Count, i.Total, DocumentTime.ToLocal(i.Date, i.TimeUtc))).ToList();
    }

    /// <summary>Reopen a draft for editing: the full invoice with its lines. Refuses non-drafts.</summary>
    public async Task<PurchaseInvoice> GetDraftAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (invoice.Status != DocumentStatus.Draft)
            throw new DomainException("الفاتورة دي مش مسودة. المسودات بس هي اللي بتتفتح للتعديل.");
        return invoice;
    }

    /// <summary>
    /// Replace a draft's header and lines wholesale with the edited input (A2: update the same
    /// draft, no copies). Refuses posted/voided invoices; nothing is saved if any line is invalid.
    /// </summary>
    public async Task<Guid> UpdateDraftAsync(Guid invoiceId, CreatePurchaseInvoiceInput input, CancellationToken ct = default)
    {
        InputGuards.GuardNotes(input.Notes);
        InputGuards.GuardHeaderDiscount(input.InvoiceDiscountKind, input.InvoiceDiscountValue, "خصم الفاتورة");
        InputGuards.RequireNonNegativePounds(input.OtherCharges, "المصاريف الإضافية");

        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (invoice.Status != DocumentStatus.Draft)
            throw new DomainException("لا يمكن تعديل فاتورة مرحلة أو ملغاة. التعديل على المسودات فقط.");

        // Validate every line (product/unit lookups, caps) BEFORE mutating the draft.
        var resolved = new List<(Domain.Entities.Products.Product Product, Domain.Entities.Products.ProductUnit Unit, InvoiceLineInput Line)>();
        foreach (var line in input.Lines)
        {
            InputGuards.GuardInvoiceLine(line.Quantity, line.UnitPrice, line.DiscountKind, line.DiscountValue,
                "سطر فاتورة الشراء");
            var product = await catalog.GetProductWithUnitsAsync(line.ProductId, ct)
                ?? throw new DomainException($"Product not found: {line.ProductId}");
            var unit = product.Units.FirstOrDefault(u => u.Id == line.ProductUnitId)
                ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");
            if (unit.IsArchived)
                throw new DomainException($"الوحدة المختارة من '{product.Name}' مؤرشفة ولا تصلح للشراء.");
            if (product.TracksExpiry && string.IsNullOrWhiteSpace(line.BatchNo))
                throw new DomainException(
                    $"Batch number and expiry are required for tracked product '{product.Name}' (PO-01).");
            resolved.Add((product, unit, line));
        }

        invoice.SetHeader(input.Date, input.SupplierId, input.SupplierInvoiceNumber,
            input.WarehouseId, input.DueDate, input.Notes,
            input.Time is null ? invoice.TimeUtc : DocumentTime.ToUtc(input.Date, input.Time, clock.UtcNow, await business.ZoneAsync(ct)));
        foreach (var lineId in invoice.Lines.Select(l => l.Id).ToList())
            invoice.RemoveLine(lineId);
        foreach (var (product, unit, line) in resolved)
            AddResolvedLine(invoice, product, unit, line, await UnitNameAsync(unit, ct));
        invoice.SetDiscount(input.InvoiceDiscountKind, ToDiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue));
        invoice.SetOtherCharges(Money.FromPounds(input.OtherCharges));

        await uow.SaveChangesAsync(ct);
        return invoice.Id;
    }

    /// <summary>
    /// Hard-delete a draft (A2). Posted documents are never deleted, only voided (GEN-02);
    /// a draft has no stock, payment or ledger effects, so deletion is safe.
    /// </summary>
    public async Task DeleteDraftAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (invoice.Status != DocumentStatus.Draft)
            throw new DomainException("لا يمكن مسح فاتورة مرحلة. المستندات المرحلة بتتلغى فقط ومبتتمسحش.");
        invoices.Remove(invoice);
        await uow.SaveChangesAsync(ct);
    }

    /// <summary>Invoice history list for the F-screens: any status, filtered, newest first.</summary>
    public async Task<IReadOnlyList<InvoiceHistoryRow>> ListInvoiceHistoryAsync(
        DocumentStatus? status = null, Guid? supplierId = null, DateOnly? from = null, DateOnly? to = null,
        string? numberContains = null, int take = 200, CancellationToken ct = default)
    {
        var list = await invoices.SearchAsync(status, supplierId, from, to,
            string.IsNullOrWhiteSpace(numberContains) ? null : numberContains.Trim(), take, ct);
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        return list.Select(i => new InvoiceHistoryRow(
            i.Id, i.Number, i.Date, i.SupplierId,
            i.SupplierId is { } sid && parties.TryGetValue(sid, out var name) ? name : null,
            i.Total, i.PaidAmount, i.Status, DocumentTime.ToLocal(i.Date, i.TimeUtc))).ToList();
    }

    /// <summary>Posted purchases of one supplier only, newest document date/time first.</summary>
    public async Task<IReadOnlyList<SupplierInvoiceBrief>> GetSupplierInvoiceBriefAsync(
        Guid supplierId, int take = 10, CancellationToken ct = default)
    {
        var list = await invoices.SearchAsync(DocumentStatus.Posted, supplierId, null, null, null, Math.Clamp(take, 1, 100), ct);
        var rows = new List<SupplierInvoiceBrief>();
        foreach (var i in list)
        {
            var full = await invoices.GetWithLinesAsync(i.Id,ct) ?? i;
            rows.Add(new SupplierInvoiceBrief(i.Id,i.Number,i.Date,DocumentTime.ToLocal(i.Date,i.TimeUtc),full.Lines.Count,i.GrandTotal));
        }
        return rows;
    }

    /// <summary>
    /// Historical preview data only, read-only: a posted or voided (canceled) purchase keeps its
    /// stored snapshot for preview/print, matching the sales archive. Drafts and unknown ids return
    /// null, and nothing here can mutate the document.
    /// </summary>
    public async Task<PurchaseInvoice?> GetPostedForPreviewAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct);
        return invoice is { Number: not null } && invoice.Status != DocumentStatus.Draft ? invoice : null;
    }

    private static long ToDiscountRaw(DiscountKind kind, decimal value) => kind switch
    {
        DiscountKind.None => 0,
        DiscountKind.Percentage => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        DiscountKind.Amount => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        _ => throw new DomainException($"Unknown discount kind: {kind}")
    };
}
