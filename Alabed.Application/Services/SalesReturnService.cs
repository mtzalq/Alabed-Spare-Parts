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
/// Sales return use cases (RET-01..07). Draft creation with optional link to the original
/// invoice (D-17): linked lines inherit price/discount from the original line (T-RET-02b)
/// and are capped at sold-minus-previously-returned at posting (RET-06). Posting writes
/// the number (PO-04), the reverse stock movement (RET-04), the settlement chosen at
/// posting (RET-03: credit on account or cash-refund disbursement voucher), and an audit
/// entry - one commit. Void reverses the movements (PO-21).
/// </summary>
public class SalesReturnService(
    ISalesReturnRepository returns,
    ISalesInvoiceRepository invoices,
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

    /// <summary>
    /// Return-total preview for the screen (review claim 3): builds the return exactly as a draft would
    /// (price and discount from the original lines, header discount apportioned with the cumulative-rounding rule)
    /// but persists nothing. The number it returns is the one posting will use unless other returns land first.
    /// </summary>
    public async Task<ReturnTotalPreview> PreviewTotalAsync(CreateSalesReturnInput input, CancellationToken ct = default)
    {
        var ret = await BuildAsync(input, ct);
        var shares = ret.Lines.OrderBy(l => l.LineNo).Select(l => l.InvoiceDiscountShare).ToList();
        return new ReturnTotalPreview(ret.Total, Money.FromPiastres(shares.Sum(x => x.Piastres)), shares);
    }

    public async Task<Guid> CreateDraftAsync(CreateSalesReturnInput input, CancellationToken ct = default)
    {
        var ret = await BuildAsync(input, ct);
        await returns.AddAsync(ret, ct);
        await uow.SaveChangesAsync(ct);
        return ret.Id;
    }

    private async Task<SalesReturn> BuildAsync(CreateSalesReturnInput input, CancellationToken ct)
    {
        InputGuards.GuardNotes(input.Notes);
        foreach (var line in input.Lines)
        {
            InputGuards.RequirePositiveUnits(line.Quantity, "كمية المرتجع");
            if (line.UnitPrice is not null)
                InputGuards.RequireNonNegativePounds(line.UnitPrice.Value, "سعر المرتجع");
        }

        SalesInvoice? original = null;
        if (input.SalesInvoiceId is not null)
        {
            original = await invoices.GetWithLinesAsync(input.SalesInvoiceId.Value, ct)
                ?? throw new DomainException("Original invoice not found.");
            if (original.Status != DocumentStatus.Posted)
                throw new DomainException("A return can link only to a posted invoice.");
            if (original.CustomerId != input.CustomerId)
                throw new DomainException("عميل المرتجع لازم يطابق عميل الفاتورة الأصلية.");
        }

        var ret = new SalesReturn(
            input.Date, input.CustomerId, input.WarehouseId ?? original?.WarehouseId, input.SalesInvoiceId, input.Notes, clock.UtcNow);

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
                    source.UnitPrice, source.DiscountKind, source.DiscountValue,
                    line.BatchId ?? source.BatchId);
                // PO-46(4): inherit the source line's snapshot when present (the unit/factor actually sold).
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
    /// PO decision (v24): a linked return credits the customer only what he actually paid for the
    /// returned units - the invoice's header discount is apportioned to the returned quantity and
    /// netted out of the return total. Each source line's discount share D_l comes from the same
    /// largest-remainder distribution used on invoices (DIS-02); a return credits the increment of
    /// the cumulative rounded share round(D_l x returnedSoFar / lineQty), so partial returns sum
    /// exactly and a full return credits the invoice net (T-RET-02b updated).
    /// </summary>
    private async Task ApportionInvoiceDiscountAsync(SalesReturn ret, SalesInvoice? original, CancellationToken ct)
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
        if (ret.SalesInvoiceId is not null)
        {
            var original = await invoices.GetWithLinesAsync(ret.SalesInvoiceId.Value, ct)
                ?? throw new DomainException("Original invoice not found.");

            if (original.Status != DocumentStatus.Posted)
                throw new DomainException("المرتجع لازم يرتبط بفاتورة مرحلة.");
            if (original.CustomerId != ret.CustomerId)
                throw new DomainException("عميل المرتجع لازم يطابق عميل الفاتورة الأصلية.");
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
            throw new DomainException("مرتجع المبيعات من غير مخزن محدد. اختار المخزن من المستند الأول وبعدين رحّله. النظام مش بيختار مخزن لوحده.");
        }

        // Cash refund hands back real money: only what the customer actually has with us.
        // Debit-positive balance > 0 means they still owe us, so the return must settle as
        // credit on account instead of cash (product-owner call, T-RET-03b).
        if (options.RefundMethod == RefundMethod.CashRefund)
        {
            var ledger = new PartyLedgerService(catalog, invoices, null, payments, returns);
            var balance = await ledger.GetBalanceAsync(ret.CustomerId, ct);
            if (balance > Money.Zero)
                throw new DomainException(
                    "الرد النقدي غير متاح: العميل عليه مديونية قائمة. اختر تسوية المرتجع كرصيد دائن أو حصل المديونية أولا (RET-03).");
        }

        // Resolve all attributed costs before numbering or posting. Include pending rows so
        // duplicate return lines cannot consume the same layer twice.
        var plannedMovements = new List<StockMovement>();
        if (trackInventory)
        foreach (var line in ret.Lines)
        {
            // Linked cost layers and their prior returns can live in different warehouses (PO-69).
            // Cost attribution follows the source; the receipt still goes to the explicit destination.
            var movements = (ret.SalesInvoiceId is not null
                ? await stock.GetMovementsAsync(line.ProductId,ct)
                : await stock.GetMovementsAsync(line.ProductId,warehouseId!.Value,ct)).Concat(
                plannedMovements.Where(m=>m.ProductId==line.ProductId)).ToList();
            if (ret.SalesInvoiceId is { } iid && line.SourceInvoiceLineId is { } lid
                && movements.Any(m=>m.SourceDocId==iid && m.SourceLineId==lid))
            {
                foreach (var part in SalesLineCost.Allocate(movements,iid,lid,line.BaseQuantity))
                    plannedMovements.Add(new StockMovement(line.ProductId,warehouseId.Value,line.BatchId,
                        part.Quantity,part.UnitCost,StockMovementType.SaleReturnReceipt,DocumentKind.SalesReturn,ret.Id,
                        clock.UtcNow,clock.UtcNow,line.Id,part.Amount,part.LayerId, businessDate: ret.Date, isCancellation: false));
            }
            else
            {
                Money? cost;
                Money? costAmount = null;
                if (ret.SalesInvoiceId is { } sourceId && line.SourceInvoiceLineId is { } sourceLineId)
                {
                    // Legacy rows without a source-line key (schema14 shape): provable one-to-one
                    // quantity matching or a common cost, otherwise refuse. Never pick an arbitrary issue.
                    var sourceInvoice = await invoices.GetWithLinesAsync(sourceId,ct)
                        ?? throw new DomainException("الفاتورة الأصلية غير موجودة.");
                    var sourceLine=sourceInvoice.Lines.Single(l=>l.Id==sourceLineId);
                    var candidates=movements.Where(m=>m.SourceDocType==DocumentKind.SalesInvoice && m.SourceDocId==sourceId
                        && m.MovementType==StockMovementType.SaleIssue && m.BatchId==sourceLine.BatchId).ToList();
                    var exact=candidates.Where(m=>m.BaseQuantity == -sourceLine.BaseQuantity).ToList();
                    var siblingCount=sourceInvoice.Lines.Count(l=>l.ProductId==sourceLine.ProductId
                        && l.BatchId==sourceLine.BatchId && l.BaseQuantity==sourceLine.BaseQuantity);
                    var sourceSiblings=sourceInvoice.Lines.Where(l=>l.ProductId==sourceLine.ProductId&&l.BatchId==sourceLine.BatchId).ToList();
                    var originalShape=candidates.Count==sourceSiblings.Count
                        && candidates.Sum(m=>m.BaseQuantity.Thousandths)==-sourceSiblings.Sum(l=>l.BaseQuantity.Thousandths);
                    if(originalShape && exact.Count==1 && siblingCount==1)
                    {
                        cost=exact[0].UnitCost;
                        // DEF-8 sibling (sales side): a proven one-to-one legacy issue still carries a sealed
                        // receipt value. Take this line's exact share of it, never unit x quantity, which loses
                        // the rounding to the piastre on every return of a broken unit price.
                        if (exact[0].CostAmount is { } sealedAmount)
                        {
                            var issueUnits = Math.Abs(exact[0].BaseQuantity.Thousandths);
                            if (issueUnits > 0)
                                costAmount = Money.FromPiastres((long)Math.Round(
                                    line.BaseQuantity.Thousandths * (decimal)sealedAmount.Piastres / issueUnits,
                                    0, MidpointRounding.AwayFromZero));
                        }
                    }
                    else if(originalShape && candidates.Count>0 && candidates.Select(m=>m.UnitCost).Distinct().Count()==1)
                        cost=candidates[0].UnitCost;
                    else throw new DomainException("تكلفة سطر البيع الأصلي مش محددة بأمان، مينفعش نرحّل المرتجع. راجع حركات الفاتورة الأول.");
                }
                else
                {
                    var issue=movements.LastOrDefault(m=>m.MovementType==StockMovementType.SaleIssue
                        && m.SourceDocType==DocumentKind.SalesInvoice && (ret.SalesInvoiceId==null || m.SourceDocId==ret.SalesInvoiceId));
                    cost=issue?.UnitCost ?? StockLedger.CurrentUnitCost(movements,await _settings.CostingMethodAsync(ct));
                }
                plannedMovements.Add(new StockMovement(line.ProductId,warehouseId.Value,line.BatchId,line.BaseQuantity,cost,
                    StockMovementType.SaleReturnReceipt,DocumentKind.SalesReturn,ret.Id,clock.UtcNow,clock.UtcNow,line.Id,
                    costAmount, businessDate: ret.Date, isCancellation: false));
            }
        }

        if (warehouseId is { } resolvedWarehouse) ret.AssignDefaultWarehouse(resolvedWarehouse);

        var number = await sequences.NextNumberAsync(DocumentKind.SalesReturn, ct);
        ret.Post(number.ToString(), options.RefundMethod, options.Reason, clock.UtcNow);

        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "SalesReturn.Post", documentKind: DocumentKind.SalesReturn, documentId: ret.Id,
                reason: options.Reason), ct);

        foreach (var movement in plannedMovements)
            await stock.AddMovementAsync(movement,ct);

        // RET-03b: cash refund = disbursement voucher from the treasury against the customer.
        if (options.RefundMethod == RefundMethod.CashRefund)
        {
            var voucher = new PartyPayment(
                ret.Date, ret.CustomerId, PaymentDirection.Disbursement, ret.Total,
                options.PaymentMethodId!.Value,
                notes: $"رد نقدي مرتجع بيع {ret.Number}",
                createdAt: clock.UtcNow);
            await payments.AddAsync(voucher, ct);
            ret.SetRefundPayment(voucher.Id);
        }

        await uow.SaveChangesAsync(ct);
        return ret.Number!;
    }

    /// <summary>PO-21: void with reason; reverse the return's movements (goods leave again), dated the void day.</summary>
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

        // Owner rule: the returned goods may already be sold again; voiding takes them out.
        if (trackInventory && ret.WarehouseId is not null && ret.Status == DocumentStatus.Posted)
        {
            var issueGuard = new StockGuard();
            foreach (var line in ret.Lines)
                issueGuard.EnsureCanIssue(
                    await stock.GetMovementsAsync(line.ProductId, ret.WarehouseId.Value, ct),
                    line.ProductId, line.BatchId, line.BaseQuantity, line.ProductName, sale: false);
        }

        // PO-59 audit: same value-sufficiency rule for the reversal of the return's receipts.
        if (trackInventory && ret.WarehouseId is not null)
        {
            foreach (var group in ret.Lines.GroupBy(l => l.ProductId))
            {
                var pool = await stock.GetMovementsAsync(group.Key, ret.WarehouseId.Value, ct);
                var receipts = pool.Where(m => m.SourceDocType == DocumentKind.SalesReturn && m.SourceDocId == ret.Id
                    && m.MovementType == StockMovementType.SaleReturnReceipt).ToList();
                var removeValue = receipts.Where(m => m.UnitCost is not null)
                    .Sum(m => m.CostAmount?.Piastres ?? m.UnitCost!.Value.Times(m.BaseQuantity).Piastres);
                if (!StockLedger.CanRemove(pool, group.Sum(l => l.BaseQuantity.Thousandths), removeValue))
                    throw new DomainException(
                        "المرتجع ده مينفعش يتلغي لأن جزء من بضاعته اتصرف وقيمته دخل في التكلفة. لو التسجيل كان غلط، صحح بمستند جديد حسب اللي حصل فعلا (مش بإلغاء المرتجع).");
            }
        }

        var voidAt = clock.UtcNow;
        ret.Void(reason, voidAt, await business.DateOfAsync(voidAt, ct)); // validates reason and double-void BEFORE anything changes
        refund?.Void(reason, clock.UtcNow);

        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "SalesReturn.Void", documentKind: DocumentKind.SalesReturn,
                documentId: ret.Id, reason: reason,
                linkedDocumentIds: refund is null ? null : [refund.Id]), ct);

        if (trackInventory && ret.WarehouseId is not null)
        {
            var matchedMovementIds = new HashSet<Guid>();
            foreach (var line in ret.Lines)
            {
                var movements = await stock.GetMovementsAsync(line.ProductId, ret.WarehouseId.Value, ct);
                var attributed = movements.Where(m=>m.SourceDocId==ret.Id && m.SourceDocType==DocumentKind.SalesReturn
                    && m.SourceLineId==line.Id && m.MovementType==StockMovementType.SaleReturnReceipt).ToList();
                if (attributed.Count>0)
                {
                    foreach(var m in attributed)
                        await stock.AddMovementAsync(new StockMovement(line.ProductId,ret.WarehouseId.Value,m.BatchId,
                            -m.BaseQuantity,m.UnitCost,StockMovementType.SaleIssue,DocumentKind.SalesReturn,ret.Id,
                            clock.UtcNow,clock.UtcNow,line.Id,m.CostAmount is { } total ? -total : null,m.CostLayerId, businessDate: ret.VoidBusinessDate, isCancellation: true),ct);
                    continue;
                }
                // Per line: earliest return movement not consumed by another same-product line.
                var original = movements.FirstOrDefault(m =>
                    m.MovementType == StockMovementType.SaleReturnReceipt &&
                    m.SourceDocType == DocumentKind.SalesReturn &&
                    m.SourceDocId == ret.Id &&
                    m.BatchId == line.BatchId &&
                    !matchedMovementIds.Contains(m.Id));
                if (original is not null)
                    matchedMovementIds.Add(original.Id);

                var amount = StockLedger.ExactOutgoingAmount(movements, line.BaseQuantity, out var exactUnitCost);
                var voidIssue = new StockMovement(
                    line.ProductId, ret.WarehouseId.Value, line.BatchId,
                    -line.BaseQuantity, exactUnitCost ?? original?.UnitCost,
                    StockMovementType.SaleIssue, DocumentKind.SalesReturn, ret.Id,
                    clock.UtcNow, clock.UtcNow, sourceLineId: line.Id, costAmount: amount, businessDate: ret.VoidBusinessDate, isCancellation: true);
                if (amount is null) voidIssue.MarkUnstamped();
                await stock.AddMovementAsync(voidIssue, ct);
            }
        }

        await uow.SaveChangesAsync(ct);
    }

    // ---- D-UX-15 / DEF-141: return-source invoice picker ----

    /// <summary>Posted sales invoices that still have anything left to return, newest first.</summary>
    public async Task<IReadOnlyList<ReturnableInvoiceRow>> ListReturnableInvoicesAsync(
        Guid? customerId = null, string? numberContains = null, int take = 50, CancellationToken ct = default)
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
            var posted = await invoices.SearchPostedWithLinesAsync(customerId, search, skip, batchSize, ct);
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
                        inv.Id, inv.Number ?? string.Empty, inv.Date, inv.CustomerId,
                        inv.CustomerId is { } cid && parties.TryGetValue(cid, out var name) ? name : null,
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
                l.UnitPrice, l.DiscountKind, l.DiscountValue, l.LineTotal));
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
