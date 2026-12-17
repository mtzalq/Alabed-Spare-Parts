using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Returns;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>
/// Purchase return use cases (RET-01..07). Draft creation with optional link to the original
/// invoice (D-17): linked lines inherit price/discount from the original line (T-RET-02b)
/// and are capped at sold-minus-previously-returned at posting (RET-06). Posting writes
/// the number (PO-04), the reverse stock movement (RET-04), the settlement chosen at
/// posting (RET-03: credit on account or cash-refund disbursement voucher), and an audit
/// entry - one commit. Void reverses the movements (PO-21).
/// </summary>
public class PurchaseReturnService(
    IPurchaseReturnRepository returns,
    IPurchaseInvoiceRepository invoices,
    ICatalogRepository catalog,
    IStockRepository stock,
    IDocumentSequenceRepository sequences,
    IPartyPaymentRepository payments,
    ISettingsRepository settingsRepo,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null)
{
    private readonly SettingsService _settings = new(settingsRepo);
    private readonly BusinessDateService business = new(clock, settingsRepo);

    /// <summary>Return-total preview for the screen: same build as a draft (original line price/discount, header-discount share), persists nothing.</summary>
    public async Task<ReturnTotalPreview> PreviewTotalAsync(CreatePurchaseReturnInput input, CancellationToken ct = default)
    {
        var ret = await BuildAsync(input, ct);
        var shares = ret.Lines.OrderBy(l => l.LineNo).Select(l => l.InvoiceDiscountShare).ToList();
        return new ReturnTotalPreview(ret.Total, Money.FromPiastres(shares.Sum(x => x.Piastres)), shares);
    }

    public async Task<Guid> CreateDraftAsync(CreatePurchaseReturnInput input, CancellationToken ct = default)
    {
        var ret = await BuildAsync(input, ct);
        await returns.AddAsync(ret, ct);
        await uow.SaveChangesAsync(ct);
        return ret.Id;
    }

    private async Task<PurchaseReturn> BuildAsync(CreatePurchaseReturnInput input, CancellationToken ct)
    {
        InputGuards.GuardNotes(input.Notes);
        foreach (var line in input.Lines)
        {
            InputGuards.RequirePositiveUnits(line.Quantity, "كمية المرتجع");
            if (line.UnitPrice is not null)
                InputGuards.RequireNonNegativePounds(line.UnitPrice.Value, "سعر المرتجع");
        }

        PurchaseInvoice? original = null;
        if (input.PurchaseInvoiceId is not null)
        {
            original = await invoices.GetWithLinesAsync(input.PurchaseInvoiceId.Value, ct)
                ?? throw new DomainException("Original invoice not found.");
            if (original.Status != DocumentStatus.Posted)
                throw new DomainException("A return can link only to a posted invoice.");
            if (original.SupplierId != input.SupplierId)
                throw new DomainException("مورد المرتجع لازم يطابق مورد الفاتورة الأصلية.");
        }

        var ret = new PurchaseReturn(
            input.Date, input.SupplierId, input.WarehouseId ?? original?.WarehouseId, input.PurchaseInvoiceId, input.Notes, clock.UtcNow);

        if (input.Lines.Count == 0)
            throw new DomainException("A return needs at least one line.");

        foreach (var line in input.Lines)
        {
            var product = await catalog.GetProductWithUnitsAsync(line.ProductId, ct)
                ?? throw new DomainException($"Product not found: {line.ProductId}");
            var unit = product.Units.FirstOrDefault(u => u.Id == line.ProductUnitId)
                ?? throw new DomainException("The selected unit does not belong to the product.");

            var quantity = Quantity.FromUnits(line.Quantity);
            var baseQuantity = quantity.TimesFactor(unit.ConversionFactor);

            if (line.SourceInvoiceLineId is not null)
            {
                if (original is null)
                    throw new DomainException("A linked line requires the return to be linked to an invoice.");

                var source = original.Lines.FirstOrDefault(l => l.Id == line.SourceInvoiceLineId.Value)
                    ?? throw new DomainException("The original invoice has no such line.");
                if (source.ProductId != line.ProductId || source.ProductUnitId != line.ProductUnitId)
                    throw new DomainException("A linked return line must match the original line's product and unit.");

                baseQuantity = ReturnSourceQuantity.Base(quantity, source.Quantity, source.BaseQuantity, source.UnitConversionFactor);
                // T-RET-02b: price and discount come from the original line, whatever the current price is.
                // BAT-06: the returning batch defaults to the batch the sale drew from.
                var linked = ret.AddLinkedLine(
                    source.Id, product.Id, unit.Id, product.Name, quantity, baseQuantity,
                    source.UnitCost, source.DiscountKind, source.DiscountValue,
                    line.BatchId ?? source.BatchId);
                linked.SetUnitSnapshot(
                    source.UnitName ?? (await catalog.GetUnitAsync(unit.UnitId, ct))?.Name ?? string.Empty,
                    ReturnSourceQuantity.Factor(source.Quantity, source.BaseQuantity, source.UnitConversionFactor));
            }
            else
            {
                if (line.UnitPrice is null)
                    throw new DomainException("An unlinked return line needs a manual price.");
                var manual = ret.AddLine(product.Id, unit.Id, product.Name, quantity, baseQuantity,
                    Money.FromPounds(line.UnitPrice.Value), line.BatchId);
                manual.SetUnitSnapshot(
                    (await catalog.GetUnitAsync(unit.UnitId, ct))?.Name ?? string.Empty, unit.ConversionFactor);
            }
        }

        await ApportionInvoiceDiscountAsync(ret, original, ct);
        return ret;
    }

    /// <summary>
    /// v25 PO decision (mirror of the sales side): a linked purchase return debits the supplier
    /// only what we actually owed for the returned units - the purchase invoice's header discount
    /// is apportioned to the returned quantity and netted out of the return total, with the same
    /// cumulative-rounding rule (partial returns sum exactly; a full return debits the invoice net,
    /// excluding OtherCharges which are not goods).
    /// </summary>
    private async Task ApportionInvoiceDiscountAsync(PurchaseReturn ret, PurchaseInvoice? original, CancellationToken ct)
    {
        foreach (var line in ret.Lines)
            line.SetInvoiceDiscountShare(Money.Zero);
        if (original is null || original.DiscountAmount.IsZero)
        {
            ret.RecalculateTotals();
            return;
        }

        var originalLines = original.Lines.OrderBy(l => l.LineNo).ToList();
        var shares = InvoicePricing.DistributeInvoiceDiscount(
            original.DiscountAmount, originalLines.Select(l => l.LineTotal).ToList());
        var shareByLineId = originalLines.Select((l, i) => (l.Id, shares[i])).ToDictionary(x => x.Id, x => x.Item2);

        foreach (var group in ret.Lines.Where(l => l.SourceInvoiceLineId is not null)
                     .GroupBy(l => l.SourceInvoiceLineId!.Value))
        {
            var source = originalLines.First(l => l.Id == group.Key);
            var lineQty = source.BaseQuantity.Thousandths;
            var discount = shareByLineId[group.Key].Piastres;
            var returnedSoFar = (await returns.GetReturnedBaseQuantityAsync(source.Id, ct)).Thousandths;

            foreach (var line in group.OrderBy(l => l.LineNo))
            {
                var before = RoundHalfAway(discount * returnedSoFar, lineQty);
                returnedSoFar += line.BaseQuantity.Thousandths;
                var after = RoundHalfAway(discount * returnedSoFar, lineQty);
                line.SetInvoiceDiscountShare(Money.FromPiastres(after - before));
            }
        }
        ret.RecalculateTotals();

        static long RoundHalfAway(long numerator, long denominator) =>
            denominator <= 0 ? 0 : (numerator + denominator / 2) / denominator;
    }

    public async Task<string> PostAsync(Guid returnId, PostReturnOptions options, CancellationToken ct = default)
    {
        var ret = await returns.GetWithLinesAsync(returnId, ct)
            ?? throw new DomainException("Return not found.");

        var warehouseId = ret.WarehouseId;
        var trackInventory = await _settings.TrackInventoryAsync(ct);

        // RET-06 / T-RET-02a / T-RET-06a: a linked line may not exceed sold minus previously returned.
        if (ret.PurchaseInvoiceId is not null)
        {
            var original = await invoices.GetWithLinesAsync(ret.PurchaseInvoiceId.Value, ct)
                ?? throw new DomainException("Original invoice not found.");

            if (original.Status != DocumentStatus.Posted)
                throw new DomainException("المرتجع لازم يرتبط بفاتورة مرحلة.");
            if (original.SupplierId != ret.SupplierId)
                throw new DomainException("مورد المرتجع لازم يطابق مورد الفاتورة الأصلية.");
            foreach (var line in ret.Lines.Where(l => l.SourceInvoiceLineId is not null))
            {
                var source = original.Lines.FirstOrDefault(l => l.Id == line.SourceInvoiceLineId)
                    ?? throw new DomainException("سطر المرتجع مش موجود في الفاتورة الأصلية.");
                if (source.ProductId != line.ProductId || source.ProductUnitId != line.ProductUnitId
                    || line.BaseQuantity != ReturnSourceQuantity.Base(line.Quantity,source.Quantity,source.BaseQuantity,source.UnitConversionFactor))
                    throw new DomainException("وحدة أو كمية المرتجع لا تطابق الفاتورة الأصلية. أعد إنشاء مسودة المرتجع.");
            }

            // DEF-92: the cap is per SOURCE invoice line - two return lines on the same
            // source line are summed before comparing with what remains.
            foreach (var group in ret.Lines.Where(l => l.SourceInvoiceLineId is not null)
                         .GroupBy(l => l.SourceInvoiceLineId!.Value))
            {
                var source = original.Lines.First(l => l.Id == group.Key);
                var alreadyReturned = await returns.GetReturnedBaseQuantityAsync(source.Id, ct);
                var requested = group.Aggregate(Quantity.Zero, (sum, l) => sum + l.BaseQuantity);
                var remaining = source.BaseQuantity - alreadyReturned;
                if (requested > remaining)
                    throw new DomainException(
                        $"الكمية المرتجعة من '{group.First().ProductName}' أكبر من المتبقي: المباع {source.BaseQuantity}, " +
                        $"مرتجع سابقا {alreadyReturned}, المتبقي {remaining} (RET-06).");
            }

            warehouseId ??= original.WarehouseId; // PO-68: recorded source identity, never a list default.

            // Recompute authoritatively at posting: previously-returned quantities may have
            // changed since the draft was created.
            await ApportionInvoiceDiscountAsync(ret, original, ct);
        }

        // Validate before numbering: a refused posting must not consume a sequence number (PO-04).
        if (options.RefundMethod == RefundMethod.None)
            throw new DomainException("Choose how to settle the return: credit balance or cash refund.");

        if (string.IsNullOrWhiteSpace(options.Reason))
            throw new DomainException("سبب المرتجع مطلوب.");

        if (options.RefundMethod == RefundMethod.CashRefund && options.PaymentMethodId is null)
            throw new DomainException("Cash refund requires a payment method.");

        if (trackInventory && warehouseId is null)
        {
            throw new DomainException("مرتجع المشتريات من غير مخزن محدد. اختار المخزن من المستند الأول وبعدين رحّله. النظام مش بيختار مخزن لوحده.");
        }

        // Cash back from the supplier only when we hold no unpaid obligation toward them:
        // a negative balance means we still owe them, so the return settles as credit.
        if (options.RefundMethod == RefundMethod.CashRefund)
        {
            var ledger = new PartyLedgerService(catalog, null, invoices, payments, null, returns);
            var balance = await ledger.GetBalanceAsync(ret.SupplierId, ct);
            if (balance < Money.Zero)
                throw new DomainException(
                    "استرداد النقد غير متاح: لسه علينا مستحقات للمورد. اختر تسوية المرتجع كرصيد أو سدد المستحقات أولا (RET-03).");
        }

        // Owner rule: goods that were already sold cannot go back to the supplier (no negative balance).
        // Checked BEFORE the number is taken, so a refused return consumes none.
        if (trackInventory)
        {
            var issueGuard = new StockGuard();
            foreach (var line in ret.Lines)
                issueGuard.EnsureCanIssue(
                    await stock.GetMovementsAsync(line.ProductId, warehouseId!.Value, ct),
                    line.ProductId, line.BatchId, line.BaseQuantity, line.ProductName, sale: false);
        }

        // Recorded receipt cost per linked source line, resolved BEFORE numbering or any write.
        // The stored receipt cost is line net / base quantity; it is not the line's displayed
        // UnitCost once a line discount, header discount or unit factor is involved. Schema14
        // has no source-line key on movements, so attribution must be provable or refused.
        var linkedCosts = new Dictionary<Guid,(Money? UnitCost, Money? CostAmount, Quantity BaseQuantity)>();
        if (trackInventory && ret.PurchaseInvoiceId is { } purchaseId)
        {
            var sourceInvoice = await invoices.GetWithLinesAsync(purchaseId,ct)
                ?? throw new DomainException("الفاتورة الأصلية غير موجودة.");
            foreach (var line in ret.Lines.Where(l=>l.SourceInvoiceLineId is not null))
            {
                var sourceLine = sourceInvoice.Lines.Single(l=>l.Id==line.SourceInvoiceLineId);
                var candidates = (await stock.GetMovementsAsync(line.ProductId,ct))
                    .Where(m=>m.SourceDocType==DocumentKind.PurchaseInvoice && m.SourceDocId==purchaseId
                        && m.MovementType==StockMovementType.PurchaseReceipt && m.BatchId==sourceLine.BatchId).ToList();
                var sourceSiblings = sourceInvoice.Lines
                    .Where(l=>l.ProductId==sourceLine.ProductId && l.BatchId==sourceLine.BatchId).ToList();
                var originalShape = candidates.Count==sourceSiblings.Count
                    && candidates.Sum(m=>m.BaseQuantity.Thousandths)==sourceSiblings.Sum(l=>l.BaseQuantity.Thousandths);
                var exact = candidates.Where(m=>m.BaseQuantity==sourceLine.BaseQuantity).ToList();
                var sameQuantitySiblings = sourceSiblings.Count(l=>l.BaseQuantity==sourceLine.BaseQuantity);
                if (originalShape && exact.Count==1 && sameQuantitySiblings==1)
                    linkedCosts[line.Id] = (exact[0].UnitCost, exact[0].CostAmount, exact[0].BaseQuantity);
                else if (originalShape && candidates.Count>0 && candidates.Select(m=>m.UnitCost).Distinct().Count()==1)
                    linkedCosts[line.Id] = (candidates[0].UnitCost, candidates[0].CostAmount, candidates[0].BaseQuantity);
                else throw new DomainException("تكلفة سطر الشراء الأصلي مش محددة بأمان، مينفعش نرحّل المرتجع. راجع حركات الفاتورة الأول.");
            }
        }

        if (warehouseId is { } resolvedWarehouse) ret.AssignDefaultWarehouse(resolvedWarehouse);

        var number = await sequences.NextNumberAsync(DocumentKind.PurchaseReturn, ct);
        ret.Post(number.ToString(), options.RefundMethod, options.Reason, clock.UtcNow);

        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "PurchaseReturn.Post", documentKind: DocumentKind.PurchaseReturn, documentId: ret.Id,
                reason: options.Reason), ct);

        // RET-04: automatic reverse movement per line - goods leave back to the supplier, at the purchase cost.
        var clampBound = false;
        var pendingIssues = new List<StockMovement>();
        if (trackInventory)
        {
            foreach (var line in ret.Lines)
            {
                // Same-product lines in one return: a later line sees the earlier line's pending deduction,
                // so stamps can never add up to more than the pool holds.
                var movements = (await stock.GetMovementsAsync(line.ProductId, warehouseId!.Value, ct))
                    .Concat(pendingIssues.Where(p => p.ProductId == line.ProductId)).ToList();
                var issue = movements.LastOrDefault(m =>
                    m.MovementType == StockMovementType.PurchaseReceipt &&
                    m.SourceDocType == DocumentKind.PurchaseInvoice &&
                    (ret.PurchaseInvoiceId is null || m.SourceDocId == ret.PurchaseInvoiceId));
                var cost = linkedCosts.TryGetValue(line.Id,out var linkedCost) ? linkedCost.UnitCost
                    : issue?.UnitCost ?? StockLedger.CurrentUnitCost(movements, await _settings.CostingMethodAsync(ct));

                Money? amount; Money? exactUnitCost;
                if (linkedCosts.TryGetValue(line.Id, out var attributed) && attributed.UnitCost is { } receiptUnit)
                {
                    // v36d wins for linked returns: the stamp is the attributable receipt value of the
                    // returned quantity, clamped to the pool so a stamped stream never goes negative.
                    // A return that empties the pool takes the exact remainder (closes at zero).
                    var position = StockLedger.Replay(movements);
                    var poolValue = Math.Max(position.StockValue.Piastres, 0);
                    // DEF-8: the share comes from the receipt's EXACT stamped value, never from a unit
                    // price rounded to the piastre (1200 x 8.33 was 4.00 short on a 10,000.00 line).
                    var receiptValue = attributed.CostAmount is { } receiptAmount && attributed.BaseQuantity.Thousandths > 0
                        ? (long)Math.Round(line.BaseQuantity.Thousandths * (decimal)receiptAmount.Piastres
                            / attributed.BaseQuantity.Thousandths, 0, MidpointRounding.AwayFromZero)
                        : (long)Math.Round(line.BaseQuantity.Thousandths * (decimal)receiptUnit.Piastres / 1000m,
                            0, MidpointRounding.AwayFromZero);
                    var take = line.BaseQuantity.Thousandths >= position.QuantityOnHand.Thousandths && !position.CostUnknown
                        ? poolValue : Math.Min(receiptValue, poolValue);
                    amount = position.CostUnknown ? null : Money.FromPiastres(-take);
                    exactUnitCost = receiptUnit;
                    // PO-60: the clamp bound, so the stock removed is less than the receipt-attributed value.
                    // The return still posts; the difference is stored and shown (supplier credit - stock removed).
                    if (!position.CostUnknown && take < receiptValue) clampBound = true;
                }
                else amount = StockLedger.ExactOutgoingAmount(movements, line.BaseQuantity, out exactUnitCost);
                var returnIssue = new StockMovement(
                    line.ProductId, warehouseId!.Value, line.BatchId,
                    -line.BaseQuantity, exactUnitCost ?? cost,
                    StockMovementType.PurchaseReturnIssue, DocumentKind.PurchaseReturn, ret.Id,
                    clock.UtcNow, clock.UtcNow, costAmount: amount, businessDate: ret.Date, isCancellation: false);
                if (amount is null) returnIssue.MarkUnstamped();
                pendingIssues.Add(returnIssue);
                await stock.AddMovementAsync(returnIssue, ct);
            }
        }

        // PO-60/PO-63 (document level, linked and unlinked): variance = return total (credited prices) minus
        // the sum of the stamped issues of this return, stored whenever nonzero. Skipped when any issue is
        // unstamped (unknown-cost pool): there is no exact stock value to compare against.
        if (trackInventory && pendingIssues.Count > 0 && pendingIssues.All(m => m.CostAmount is not null))
        {
            var stamped = pendingIssues.Sum(m => -(m.CostAmount!.Value.Piastres));
            var variance = ret.Total.Piastres - stamped;
            if (variance != 0) ret.RecordValuationVariance(Money.FromPiastres(variance));
        }

        // RET-03b: cash refund = receipt voucher into the treasury from the supplier.
        if (options.RefundMethod == RefundMethod.CashRefund)
        {
            var voucher = new PartyPayment(
                ret.Date, ret.SupplierId, PaymentDirection.Receipt, ret.Total,
                options.PaymentMethodId!.Value,
                notes: $"رد نقدي مرتجع شراء {ret.Number}",
                createdAt: clock.UtcNow);
            await payments.AddAsync(voucher, ct);
            ret.SetRefundPayment(voucher.Id);
        }

        await uow.SaveChangesAsync(ct);
        return ret.Number!;
    }

    /// <summary>
    /// PO-60: the plain Arabic valuation-difference line for a posted return, or null when there is none.
    /// Document level: return total (credited prices) vs the sum of the stamped issues, when any linked clamp bound.
    /// </summary>
    public async Task<string?> GetValuationVarianceNoteAsync(Guid returnId, CancellationToken ct = default)
    {
        var ret = await returns.GetWithLinesAsync(returnId, ct) ?? throw new DomainException("Return not found.");
        if (ret.ValuationVariance.IsZero) return null;
        var credit = ret.Total;                          // credited prices, after the header-discount share
        var stockRemoved = credit - ret.ValuationVariance;
        var side = ret.ValuationVariance.IsNegative ? "ضدك" : "لصالحك";
        var diff = ret.ValuationVariance.IsNegative ? -ret.ValuationVariance : ret.ValuationVariance;
        return $"فرق تقييم: المورد هيخصم {credit} والمخزون نزل {stockRemoved}، الفرق {diff} {side}";
    }

    /// <summary>PO-21: void with reason; reverse the return's movements (goods come back in), dated the void day.</summary>
    public async Task VoidAsync(Guid returnId, string reason, CancellationToken ct = default)
    {
        var ret = await returns.GetWithLinesAsync(returnId, ct)
            ?? throw new DomainException("Return not found.");

        // DEF-93: voiding a cash-refund return voids its refund voucher with it - one reason,
        // one commit, audit-linked (same atomic pattern as voiding an invoice with payments).
        var refund = ret.RefundPaymentId is not null
            ? await payments.GetWithAllocationsAsync(ret.RefundPaymentId.Value, ct)
            : null;

        var trackInventory = await _settings.TrackInventoryAsync(ct);

        var voidAt = clock.UtcNow;
        ret.Void(reason, voidAt, await business.DateOfAsync(voidAt, ct)); // validates reason and double-void BEFORE anything changes
        refund?.Void(reason, clock.UtcNow);

        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "PurchaseReturn.Void", documentKind: DocumentKind.PurchaseReturn,
                documentId: ret.Id, reason: reason,
                linkedDocumentIds: refund is null ? null : [refund.Id]), ct);

        if (trackInventory && ret.WarehouseId is not null)
        {
            var matchedMovementIds = new HashSet<Guid>();
            foreach (var line in ret.Lines)
            {
                var movements = await stock.GetMovementsAsync(line.ProductId, ret.WarehouseId.Value, ct);
                // Per line: earliest return movement not consumed by another same-product line.
                var original = movements.FirstOrDefault(m =>
                    m.MovementType == StockMovementType.PurchaseReturnIssue &&
                    m.SourceDocType == DocumentKind.PurchaseReturn &&
                    m.SourceDocId == ret.Id &&
                    m.BatchId == line.BatchId &&
                    !matchedMovementIds.Contains(m.Id));
                if (original is not null)
                    matchedMovementIds.Add(original.Id);

                // PO-60: the void restores EXACTLY what the issue removed (the stamped value), never the
                // receipt cost, so a clamped return cannot create value from nothing.
                var restore = new StockMovement(
                    line.ProductId, ret.WarehouseId.Value, line.BatchId,
                    line.BaseQuantity, original?.UnitCost,
                    StockMovementType.PurchaseReceipt, DocumentKind.PurchaseReturn, ret.Id,
                    clock.UtcNow, clock.UtcNow,
                    costAmount: original?.CostAmount is { } stamped ? -stamped : null, businessDate: ret.VoidBusinessDate, isCancellation: true);
                if (original is { CostAmount: null, CostUnknown: true }) restore.MarkUnstamped();
                await stock.AddMovementAsync(restore, ct);
            }
        }

        await uow.SaveChangesAsync(ct);
    }

    // ---- D-UX-15 / DEF-141: return-source invoice picker ----

    /// <summary>Posted purchase invoices that still have anything left to return, newest first.</summary>
    public async Task<IReadOnlyList<ReturnableInvoiceRow>> ListReturnableInvoicesAsync(
        Guid? supplierId = null, string? numberContains = null, int take = 50, CancellationToken ct = default)
    {
        var search = string.IsNullOrWhiteSpace(numberContains) ? null : numberContains.Trim();
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);

        // take counts invoices that SURVIVE the fully-returned filter, not raw SQL rows
        // (v30 tester finding): page until take rows survive or the list is exhausted.
        var rows = new List<ReturnableInvoiceRow>();
        var batchSize = Math.Max(take, 20);
        var skip = 0;
        while (rows.Count < take)
        {
            var posted = await invoices.SearchPostedWithLinesAsync(supplierId, search, skip, batchSize, ct);
            if (posted.Count == 0)
                break;

            var returned = await returns.GetReturnedBaseQuantitiesAsync(
                posted.SelectMany(i => i.Lines.Select(l => l.Id)).ToList(), ct);
            foreach (var inv in posted)
            {
                var fullyReturned = inv.Lines.Count > 0 && inv.Lines.All(l =>
                    returned.TryGetValue(l.Id, out var q) && q >= l.BaseQuantity);
                if (!fullyReturned)
                    rows.Add(new ReturnableInvoiceRow(
                        inv.Id, inv.Number ?? string.Empty, inv.Date, inv.SupplierId,
                        inv.SupplierId is { } cid && parties.TryGetValue(cid, out var name) ? name : null,
                        inv.Total, inv.PaidAmount, inv.Lines.Count));
                if (rows.Count == take)
                    break;
            }
            if (posted.Count < batchSize)
                break;
            skip += posted.Count;
        }
        return rows;
    }

    /// <summary>
    /// Lines of a picked posted invoice with remaining returnable quantities (RET-06 cap source);
    /// lines with nothing left are omitted.
    /// </summary>
    public async Task<IReadOnlyList<ReturnableLineRow>> GetReturnableLinesAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var inv = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (inv.Status != DocumentStatus.Posted)
            throw new DomainException("المرتجع بيتعمل من فاتورة مرحلة بس.");

        var returned = await returns.GetReturnedBaseQuantitiesAsync(inv.Lines.Select(l => l.Id).ToList(), ct);
        var rows = new List<ReturnableLineRow>();
        foreach (var l in inv.Lines)
        {
            var already = returned.TryGetValue(l.Id, out var q) ? q : Quantity.Zero;
            var remaining = l.BaseQuantity - already;
            if (remaining <= Quantity.Zero)
                continue;
            rows.Add(new ReturnableLineRow(
                l.Id, l.ProductId, l.ProductUnitId, l.ProductName,
                l.Quantity, already, remaining, InSoldUnit(l.Quantity, l.BaseQuantity, remaining),
                l.UnitCost, l.DiscountKind, l.DiscountValue, l.LineTotal));
        }
        return rows;
    }

    private static Quantity InSoldUnit(Quantity soldQuantity, Quantity soldBase, Quantity remainingBase)
    {
        if (soldBase.Thousandths == 0)
            return Quantity.Zero;
        var thousandths = (long)Math.Round(
            (decimal)remainingBase.Thousandths * soldQuantity.Thousandths / soldBase.Thousandths,
            0, MidpointRounding.AwayFromZero);
        return Quantity.FromThousandths(thousandths);
    }
}
