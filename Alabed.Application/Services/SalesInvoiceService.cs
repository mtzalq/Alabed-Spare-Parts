using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Payments;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>
/// Sales invoice use cases: draft creation, posting (numbering at post per PO-04, stock
/// movements when tracking per D-03, non-blocking warnings per GEN-08, full-cash-payment
/// shortcut per SAL-04/PO-14), and void with reverse movements per PO-21.
/// </summary>
public class SalesInvoiceService(
    ISalesInvoiceRepository invoices,
    IPurchaseInvoiceRepository purchaseInvoices,
    ICatalogRepository catalog,
    IStockRepository stock,
    IDocumentSequenceRepository sequences,
    IPartyPaymentRepository payments,
    ISettingsRepository settingsRepo,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null,
    ISalesReturnRepository? salesReturns = null)
{
    private readonly SettingsService _settings = new(settingsRepo);
    private readonly BusinessDateService business = new(clock, settingsRepo);

    /// <summary>
    /// Void-chain guard (v24 review): voiding an invoice that has POSTED returns would reverse
    /// stock the return already brought back and erase the debt while keeping the credit. The
    /// returns must be voided first (their void unwinds their own movements and vouchers).
    /// </summary>
    private async Task EnsureNoPostedReturnsAsync(Domain.Entities.Invoices.SalesInvoice invoice, CancellationToken ct)
    {
        if (salesReturns is null)
            return;
        if ((await salesReturns.ListPostedAsync(ct: ct)).Any(r => r.SalesInvoiceId == invoice.Id))
            throw new DomainException("لا يمكن إلغاء فاتورة عليها مرتجعات مرحلة. الغي المرتجعات الأول.");
    }

    public async Task<Guid> CreateDraftAsync(CreateSalesInvoiceInput input, CancellationToken ct = default)
    {
        InputGuards.GuardNotes(input.Notes);
        InputGuards.GuardHeaderDiscount(input.InvoiceDiscountKind, input.InvoiceDiscountValue, "خصم الفاتورة");

        var invoice = new SalesInvoice(
            input.Date, input.CustomerId, input.PriceListId, input.WarehouseId,
            input.DueDate, input.Notes, clock.UtcNow,
            DocumentTime.ToUtc(input.Date, input.Time, clock.UtcNow, await business.ZoneAsync(ct)));

        foreach (var line in input.Lines)
            await AddLineInternalAsync(invoice, line, ct);

        invoice.SetDiscount(input.InvoiceDiscountKind, ToDiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue));

        await invoices.AddAsync(invoice, ct);
        await uow.SaveChangesAsync(ct);
        return invoice.Id;
    }

    private async Task AddLineInternalAsync(SalesInvoice invoice, InvoiceLineInput line, CancellationToken ct)
    {
        var product = await catalog.GetProductWithUnitsAsync(line.ProductId, ct)
            ?? throw new DomainException($"Product not found: {line.ProductId}");
        if (!product.IsActive)
            throw new DomainException("الصنف مؤرشف ولا يمكن بيعه");

        var unit = product.Units.FirstOrDefault(u => u.Id == line.ProductUnitId)
            ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");
        if (unit.IsArchived)
            throw new DomainException($"الوحدة المختارة من '{product.Name}' مؤرشفة ولا تصلح للبيع.");

        InputGuards.GuardInvoiceLine(line.Quantity, line.UnitPrice, line.DiscountKind, line.DiscountValue,
            $"سطر الصنف '{product.Name}'");
        var quantity = Quantity.FromUnits(line.Quantity);
        var baseQuantity = quantity.TimesFactor(unit.ConversionFactor);

        var added = invoice.AddLine(
            product.Id, unit.Id, product.Name, quantity, baseQuantity,
            Money.FromPounds(line.UnitPrice), line.DiscountKind,
            ToDiscountRaw(line.DiscountKind, line.DiscountValue),
            line.Description, line.BatchId);
        added.SetUnitSnapshot(await UnitNameAsync(unit, ct), unit.ConversionFactor);
    }

    /// <summary>
    /// SAL-16: add a scanned line to a draft, merging into an identical existing line
    /// (same product, unit, price; no discount/batch/note) instead of adding a row.
    /// Returns the affected line's id.
    /// </summary>
    public async Task<Guid> AddOrIncrementLineAsync(Guid invoiceId, InvoiceLineInput line, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");

        var product = await catalog.GetProductWithUnitsAsync(line.ProductId, ct)
            ?? throw new DomainException($"Product not found: {line.ProductId}");

        var unit = product.Units.FirstOrDefault(u => u.Id == line.ProductUnitId)
            ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");

        var quantity = Quantity.FromUnits(line.Quantity);
        var baseQuantity = quantity.TimesFactor(unit.ConversionFactor);

        var saved = invoice.AddOrIncrementLine(
            product.Id, unit.Id, product.Name, quantity, baseQuantity,
            Money.FromPounds(line.UnitPrice), line.DiscountKind,
            ToDiscountRaw(line.DiscountKind, line.DiscountValue),
            line.Description, line.BatchId);
        saved.SetUnitSnapshot(await UnitNameAsync(unit, ct), unit.ConversionFactor);

        await uow.SaveChangesAsync(ct);
        return saved.Id;
    }

    /// <summary>PO-25 chain: customer's last price for the item, then any customer's, then last purchase cost as reference.</summary>
    public async Task<PriceSuggestion?> SuggestPriceAsync(
        Guid productUnitId, Guid? customerId, CancellationToken ct = default)
    {
        if (customerId is not null)
        {
            var own = await invoices.GetLastSalePriceAsync(productUnitId, customerId, ct);
            if (own is not null) return new PriceSuggestion(own.Value, "CustomerLastPrice");
        }

        var any = await invoices.GetLastSalePriceAsync(productUnitId, null, ct);
        if (any is not null) return new PriceSuggestion(any.Value, "AnyCustomerLastPrice");

        var purchase = await purchaseInvoices.GetLastPurchaseCostAsync(productUnitId, ct);
        return purchase is not null ? new PriceSuggestion(purchase.Value, "LastPurchaseCost") : null;
    }

    public async Task<PostResult> PostAsync(Guid invoiceId, PostSalesOptions options, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");

        var trackInventory = await _settings.TrackInventoryAsync(ct);
        var costing = await _settings.CostingMethodAsync(ct);
        var warnings = new List<PostingWarning>();

        SalesInvoiceValidator.ThrowIfInvalid(invoice); // SAL-17: one aggregated message listing every bad line

        if ((options.FullCashPayment || options.ReceivedAmount is > 0m) && options.PaymentMethodId is null)
        {
            // Cash taken is never dropped: with no explicit method, use THE cash method when the shop has exactly one
            // active cash method. With none or several there is nothing safe to pick, so refuse (before any change).
            var active = (await catalog.ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).ToList();
            if (active.Count == 0)
                throw new DomainException("مفيش وسيلة الدفع متسجلة. ضيف وسيلة دفع نقدي من الإعدادات الأول عشان المبلغ المستلم يتسجل في الخزنة.");
            var cashMethods = active.Where(m => m.IsCash).ToList();
            if (cashMethods.Count == 0) cashMethods = active;          // no cash method at all: the only active method, if there is exactly one
            if (cashMethods.Count != 1)
                throw new DomainException("اختار وسيلة الدفع (نقدي/تحويل...) قبل ما تسجّل المبلغ المستلم، عشان يتسجل سند قبض في الخزنة.");
            options = options with { PaymentMethodId = cashMethods[0].Id };
        }
        if (options.ReceivedAmount is not null)
        {
            var received = Money.FromPounds(options.ReceivedAmount.Value);
            if (received < invoice.Total)
            {
                // SAL-09b: never a negative change; the difference is credit on the customer
                // and only when the user explicitly chose that.
                if (!options.AllowCreditRemainder)
                    throw new DomainException(
                        "النقدي المستلم أقل من إجمالي الفاتورة: اقبض كامل المبلغ أو فعّل خيار تسجيل الباقي آجلا على العميل (SAL-09b).");
                if (invoice.CustomerId is null)
                    throw new DomainException("تسجيل الباقي آجلا يتطلب عميلا مسجلا على الفاتورة.");
                // The gateway substitutes the walk-in cash customer for "no customer picked"
                // (SAL-15), so by posting time CustomerId is never null. A remainder on the
                // cash customer would be untraceable credit: refuse it.
                var creditCustomer = await catalog.GetPartyAsync(invoice.CustomerId.Value, ct);
                if (creditCustomer is not null && creditCustomer.Name == CatalogService.CashCustomerName)
                    throw new DomainException("اختار العميل الأول عشان الباقي يتسجل عليه");
            }

            invoice.SetReceivedAmount(received);
        }

        // Stock pre-checks and per-line cost snapshots (before posting).
        var lineCosts = new Dictionary<Guid, Money?>();
        if (trackInventory)
        {
            if (invoice.WarehouseId is null)
            {
                throw new DomainException("فاتورة البيع من غير مخزن محدد. اختار المخزن من المستند الأول وبعدين رحّله. النظام مش بيختار مخزن لوحده.");
            }

            // One replay per product per posting (approved review item): movements do not
            // change inside this loop - the new issues are written after it - so caching is exact.
            var movementCache = new Dictionary<Guid, IReadOnlyList<Alabed.Domain.Entities.Stock.StockMovement>>();
            var issueGuard = new StockGuard();
            var trackedCache = new Dictionary<Guid, bool>();
            foreach (var line in invoice.Lines)
            {
                if (!movementCache.TryGetValue(line.ProductId, out var movements))
                    movementCache[line.ProductId] = movements =
                        await stock.GetMovementsAsync(line.ProductId, invoice.WarehouseId.Value, ct);
                var position = StockLedger.Replay(movements);

                // 10.3: a product that tracks expiry is sold FROM a batch. Without one the batch balance and the
                // product balance drift apart and the expiry report becomes a guess, so the sale stops here;
                // the screen pre-selects the FEFO batch (SuggestBatchAsync) so it is one click to fix.
                if (line.BatchId is null)
                {
                    if (!trackedCache.TryGetValue(line.ProductId, out var tracksExpiry))
                        trackedCache[line.ProductId] = tracksExpiry =
                            (await catalog.GetProductAsync(line.ProductId, ct))?.TracksExpiry == true;
                    if (tracksExpiry)
                        throw new DomainException(
                            $"«{line.ProductName}» بيتتبّع بالتشغيلة والصلاحية، فلازم تختار التشغيلة اللي هتتباع منها. اضغط على خانة التشغيلة وهتلاقي الأقدم صلاحية اللي فيها رصيد مختارة لك.");
                }

                // Owner rule: never below zero; also sums two lines of the same product and checks the picked batch.
                issueGuard.EnsureCanIssue(movements, line.ProductId, line.BatchId, line.BaseQuantity,
                    line.ProductName, sale: true);

                var cost = StockLedger.CurrentUnitCostWithFallback(movements, costing, out var fellBack);
                lineCosts[line.Id] = cost;

                if ((cost is null || fellBack) && !warnings.Contains(PostingWarning.CostUnknown))
                    warnings.Add(PostingWarning.CostUnknown);

                if (cost is not null && line.UnitPrice < cost.Value && !warnings.Contains(PostingWarning.SaleBelowCost))
                    warnings.Add(PostingWarning.SaleBelowCost);
            }
        }

        // Credit limit warning (GEN-08, non-blocking).
        if (invoice.CustomerId is not null)
        {
            var customer = await catalog.GetPartyAsync(invoice.CustomerId.Value, ct);
            if (customer?.CreditLimit is not null)
            {
                var ledger = new PartyLedgerService(catalog, invoices, purchaseInvoices, payments);
                var balance = await ledger.GetBalanceAsync(customer.Id, ct);
                if (balance + invoice.Total > customer.CreditLimit.Value)
                    warnings.Add(PostingWarning.CreditLimitExceeded);
            }
        }

        var number = await sequences.NextNumberAsync(DocumentKind.SalesInvoice, ct);
        invoice.Post(number.ToString(), clock.UtcNow);

        if (audit is not null)
            await audit.AddAsync(new Alabed.Domain.Entities.Documents.AuditLog(
                clock.UtcNow, "SalesInvoice.Post", documentKind: DocumentKind.SalesInvoice, documentId: invoice.Id), ct);

        // Stock movements (negative issue per line).
        if (trackInventory)
        {
            var pending = new List<Alabed.Domain.Entities.Stock.StockMovement>();
            var poolCache = new Dictionary<Guid, IReadOnlyList<Alabed.Domain.Entities.Stock.StockMovement>>();
            foreach (var line in invoice.Lines)
            {
                if (!poolCache.TryGetValue(line.ProductId, out var pool))
                    poolCache[line.ProductId] = pool =
                        await stock.GetMovementsAsync(line.ProductId, invoice.WarehouseId!.Value, ct);
                // Exact stamped value from the pool as it stands AFTER earlier lines of this invoice.
                var amount = StockLedger.ExactOutgoingAmount(
                    pool.Concat(pending.Where(p => p.ProductId == line.ProductId)).ToList(),
                    line.BaseQuantity, out var exactUnitCost);
                var movement = new StockMovement(
                    line.ProductId, invoice.WarehouseId!.Value, line.BatchId,
                    -line.BaseQuantity, exactUnitCost ?? lineCosts[line.Id],
                    StockMovementType.SaleIssue, DocumentKind.SalesInvoice, invoice.Id,
                    clock.UtcNow, clock.UtcNow, sourceLineId: line.Id, costAmount: amount, businessDate: invoice.Date, isCancellation: false);
                if (amount is null) movement.MarkUnstamped();
                pending.Add(movement);
                await stock.AddMovementAsync(movement, ct);
            }
        }

        // Cash actually taken becomes ONE receipt allocated to this invoice, in every branch
        // (received >= total, partial + credit remainder, full-cash shortcut). PaidAmount follows the
        // allocation; change is never a voucher. (Review claim 1.)
        var cashTaken = options.FullCashPayment
            ? invoice.Total
            : options.ReceivedAmount is null ? Money.Zero
            : (invoice.ReceivedAmount!.Value < invoice.Total ? invoice.ReceivedAmount.Value : invoice.Total);
        if (!cashTaken.IsZero)
        {
            if (invoice.CustomerId is not null)
            {
                var payment = new PartyPayment(
                    invoice.Date, invoice.CustomerId.Value, PaymentDirection.Receipt,
                    cashTaken, options.PaymentMethodId!.Value,
                    notes: cashTaken < invoice.Total ? $"دفعة نقدية فاتورة بيع {invoice.Number}" : $"تحصيل كامل فاتورة بيع {invoice.Number}",
                    createdAt: clock.UtcNow, timeUtc: invoice.TimeUtc);
                payment.AddAllocation(Guid.NewGuid(), DocumentKind.SalesInvoice, invoice.Id, cashTaken);
                await payments.AddAsync(payment, ct);
            }
            // Cash customer without a party: the posting engine writes PaidAmount directly (PO-20).
            invoice.ApplyPaymentState(cashTaken);
        }

        await uow.SaveChangesAsync(ct);
        return new PostResult(invoice.Number!, warnings);
    }

    /// <summary>PO-21: void with reason; reverse movements dated the void day; the original stays visible.</summary>
    public async Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");

        if (!invoice.PaidAmount.IsZero)
            throw new DomainException(
                "Cannot void an invoice with payments. Unallocate or void its payments first (P-04 credit/refund flow is a later slice).");

        await EnsureNoPostedReturnsAsync(invoice, ct);

        var trackInventory = await _settings.TrackInventoryAsync(ct);

        var voidAt = clock.UtcNow;
        invoice.Void(reason, voidAt, await business.DateOfAsync(voidAt, ct));

        if (audit is not null)
            await audit.AddAsync(new Alabed.Domain.Entities.Documents.AuditLog(
                clock.UtcNow, "SalesInvoice.Void", documentKind: DocumentKind.SalesInvoice,
                documentId: invoice.Id, reason: reason), ct);

        // Reverse each original sale movement at its original cost, dated today.
        if (trackInventory && invoice.WarehouseId is not null)
        {
            var matchedMovementIds = new HashSet<Guid>();
            foreach (var line in invoice.Lines)
            {
                var originals = await stock.GetMovementsAsync(line.ProductId, invoice.WarehouseId.Value, ct);
                // Pair each line with the earliest original movement not already consumed by
                // another line of the same product (review: LastOrDefault reversed every
                // same-product line at the last line's cost).
                var original = originals.FirstOrDefault(m =>
                    m.SourceDocType == DocumentKind.SalesInvoice &&
                    m.SourceDocId == invoice.Id &&
                    m.MovementType == StockMovementType.SaleIssue &&
                    m.BatchId == line.BatchId &&
                    !matchedMovementIds.Contains(m.Id));
                if (original is not null)
                    matchedMovementIds.Add(original.Id);

                if (originals.Any(m => m.SourceDocId == invoice.Id && m.SourceLineId == line.Id))
                {
                    foreach (var part in SalesLineCost.Allocate(originals,invoice.Id,line.Id,line.BaseQuantity))
                        await stock.AddMovementAsync(new StockMovement(line.ProductId,invoice.WarehouseId.Value,line.BatchId,
                            part.Quantity,part.UnitCost,StockMovementType.SaleReturnReceipt,DocumentKind.SalesInvoice,invoice.Id,
                            clock.UtcNow,clock.UtcNow,line.Id,part.Amount,part.LayerId, businessDate: invoice.VoidBusinessDate, isCancellation: true),ct);
                }
                else
                    await stock.AddMovementAsync(new StockMovement(
                        line.ProductId, invoice.WarehouseId.Value, line.BatchId, line.BaseQuantity, original?.UnitCost,
                        StockMovementType.SaleReturnReceipt, DocumentKind.SalesInvoice, invoice.Id,
                        clock.UtcNow, clock.UtcNow, sourceLineId: line.Id, businessDate: invoice.VoidBusinessDate, isCancellation: true), ct);
            }
        }

        await uow.SaveChangesAsync(ct);
    }

    /// <summary>
    /// GEN-10/T-SAL-41a: one confirmed action cancels a posted invoice together with every
    /// payment allocated to it - same written reason on all of them, one atomic commit:
    /// invoice voided, payments voided (their treasury/balance effect drops out of the
    /// computed balances), stock reversed. Any failure before SaveChanges rolls everything
    /// back. The plain VoidAsync keeps refusing paid invoices as the low-level guard.
    /// </summary>
    public async Task VoidInvoiceWithPaymentsAsync(Guid invoiceId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب الإلغاء مطلوب.");

        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");

        if (invoice.Status != DocumentStatus.Posted)
            throw new DomainException("لا يمكن إلغاء فاتورة غير مرحلة.");

        await EnsureNoPostedReturnsAsync(invoice, ct);

        var trackInventory = await _settings.TrackInventoryAsync(ct);
        var voidedPaymentIds = new List<Guid>();

        // Reverse every posted payment allocated to this invoice. A payment spanning other
        // invoices is voided as a whole (same rule as PaymentService.VoidAsync) and each
        // affected invoice's payment state is adjusted, so nothing is left dangling.
        if (invoice.CustomerId is not null)
        {
            foreach (var summary in await payments.ListPostedAsync(invoice.CustomerId.Value, ct))
            {
                var payment = await payments.GetWithAllocationsAsync(summary.Id, ct);
                if (payment is null || payment.Status != DocumentStatus.Posted)
                    continue;
                if (!payment.Allocations.Any(a => a.InvoiceKind == DocumentKind.SalesInvoice && a.InvoiceId == invoice.Id))
                    continue;

                // Remove ONLY this invoice's allocations (review claim 2). Other invoices the receipt
                // paid, and any unallocated remainder, stay exactly as they were.
                var mine = payment.Allocations
                    .Where(a => a.InvoiceKind == DocumentKind.SalesInvoice && a.InvoiceId == invoice.Id).ToList();
                var mineSum = mine.Aggregate(Money.Zero, (sum, a) => sum + a.Amount);
                var createdForThisInvoiceOnly = payment.Allocations.Count == mine.Count && payment.Amount == mineSum;
                foreach (var allocation in mine)
                {
                    payment.RemoveAllocation(allocation.Id);
                    invoice.ApplyPaymentState(invoice.PaidAmount - allocation.Amount);
                }
                if (createdForThisInvoiceOnly)
                {
                    payment.Void(reason, clock.UtcNow);
                    voidedPaymentIds.Add(payment.Id);
                }
            }
        }

        var voidAt = clock.UtcNow;
        invoice.Void(reason, voidAt, await business.DateOfAsync(voidAt, ct));

        if (audit is not null)
            await audit.AddAsync(new Alabed.Domain.Entities.Documents.AuditLog(
                clock.UtcNow, "SalesInvoice.VoidWithPayments", documentKind: DocumentKind.SalesInvoice,
                documentId: invoice.Id, linkedDocumentIds: voidedPaymentIds, reason: reason), ct);

        if (trackInventory && invoice.WarehouseId is not null)
        {
            var matchedMovementIds = new HashSet<Guid>();
            foreach (var line in invoice.Lines)
            {
                var originals = await stock.GetMovementsAsync(line.ProductId, invoice.WarehouseId.Value, ct);
                // Pair each line with the earliest original movement not already consumed by
                // another line of the same product (review: LastOrDefault reversed every
                // same-product line at the last line's cost).
                var original = originals.FirstOrDefault(m =>
                    m.SourceDocType == DocumentKind.SalesInvoice &&
                    m.SourceDocId == invoice.Id &&
                    m.MovementType == StockMovementType.SaleIssue &&
                    m.BatchId == line.BatchId &&
                    !matchedMovementIds.Contains(m.Id));
                if (original is not null)
                    matchedMovementIds.Add(original.Id);

                if (originals.Any(m => m.SourceDocId == invoice.Id && m.SourceLineId == line.Id))
                {
                    foreach (var part in SalesLineCost.Allocate(originals,invoice.Id,line.Id,line.BaseQuantity))
                        await stock.AddMovementAsync(new StockMovement(line.ProductId,invoice.WarehouseId.Value,line.BatchId,
                            part.Quantity,part.UnitCost,StockMovementType.SaleReturnReceipt,DocumentKind.SalesInvoice,invoice.Id,
                            clock.UtcNow,clock.UtcNow,line.Id,part.Amount,part.LayerId, businessDate: invoice.VoidBusinessDate, isCancellation: true),ct);
                }
                else
                    await stock.AddMovementAsync(new StockMovement(
                        line.ProductId, invoice.WarehouseId.Value, line.BatchId, line.BaseQuantity, original?.UnitCost,
                        StockMovementType.SaleReturnReceipt, DocumentKind.SalesInvoice, invoice.Id,
                        clock.UtcNow, clock.UtcNow, sourceLineId: line.Id, businessDate: invoice.VoidBusinessDate, isCancellation: true), ct);
            }
        }

        await uow.SaveChangesAsync(ct); // one commit for invoice + payments + movements + audit
    }

    // ---- A2 drafts lifecycle: list / reopen / update / delete (DEF-112) ----

    /// <summary>Drafts list rows for the picker, newest first, with party name and total.</summary>
    /// <summary>
    /// 10.3: the batch a sale line defaults to for a product that tracks expiry: the earliest expiry that still
    /// has a balance in that warehouse (FEFO). Null when the product has no batch with stock there.
    /// </summary>
    public async Task<BatchPick?> SuggestBatchAsync(Guid productId, Guid warehouseId, CancellationToken ct = default)
    {
        var batches = await stock.ListBatchesAsync(productId, ct);
        if (batches.Count == 0) return null;
        var movements = await stock.GetMovementsAsync(productId, warehouseId, ct);
        var pick = batches
            .Select(b => new { Batch = b, Balance = StockLedger.Replay(movements.Where(m => m.BatchId == b.Id).ToList()).QuantityOnHand })
            .Where(x => x.Balance.Thousandths > 0)
            .OrderBy(x => x.Batch.ExpiryDate ?? DateOnly.MaxValue)
            .ThenBy(x => x.Batch.CreatedAt)
            .FirstOrDefault();
        return pick is null ? null : new BatchPick(pick.Batch.Id, pick.Batch.BatchNo, pick.Batch.ExpiryDate, pick.Balance);
    }

    public async Task<IReadOnlyList<DraftInvoiceSummary>> ListDraftsAsync(CancellationToken ct = default)
    {
        var drafts = await invoices.ListDraftsWithLinesAsync(ct);
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        return drafts.Select(i => new DraftInvoiceSummary(
            i.Id, i.Date, i.CreatedAt, i.CustomerId,
            i.CustomerId is { } cid && parties.TryGetValue(cid, out var name) ? name : null,
            i.Lines.Count, i.Total, DocumentTime.ToLocal(i.Date, i.TimeUtc))).ToList();
    }

    /// <summary>Reopen a draft for editing: the full invoice with its lines. Refuses non-drafts.</summary>
    public async Task<SalesInvoice> GetDraftAsync(Guid invoiceId, CancellationToken ct = default)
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
    public async Task<Guid> UpdateDraftAsync(Guid invoiceId, CreateSalesInvoiceInput input, CancellationToken ct = default)
    {
        InputGuards.GuardNotes(input.Notes);
        InputGuards.GuardHeaderDiscount(input.InvoiceDiscountKind, input.InvoiceDiscountValue, "خصم الفاتورة");

        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (invoice.Status != DocumentStatus.Draft)
            throw new DomainException("لا يمكن تعديل فاتورة مرحلة أو ملغاة. التعديل على المسودات فقط.");

        // Validate every line (product/unit lookups, caps) BEFORE mutating the draft.
        var resolved = new List<(Domain.Entities.Products.Product Product, Domain.Entities.Products.ProductUnit Unit, InvoiceLineInput Line)>();
        foreach (var line in input.Lines)
        {
            var product = await catalog.GetProductWithUnitsAsync(line.ProductId, ct)
                ?? throw new DomainException($"Product not found: {line.ProductId}");
            if (!product.IsActive)
                throw new DomainException("الصنف مؤرشف ولا يمكن بيعه");
            var unit = product.Units.FirstOrDefault(u => u.Id == line.ProductUnitId)
                ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");
            if (unit.IsArchived)
                throw new DomainException($"الوحدة المختارة من '{product.Name}' مؤرشفة ولا تصلح للبيع.");
            InputGuards.GuardInvoiceLine(line.Quantity, line.UnitPrice, line.DiscountKind, line.DiscountValue,
                $"سطر الصنف '{product.Name}'");
            resolved.Add((product, unit, line));
        }

        invoice.SetHeader(input.Date, input.CustomerId, input.PriceListId, input.WarehouseId, input.DueDate, input.Notes,
            input.Time is null ? invoice.TimeUtc : DocumentTime.ToUtc(input.Date, input.Time, clock.UtcNow, await business.ZoneAsync(ct)));
        foreach (var lineId in invoice.Lines.Select(l => l.Id).ToList())
            invoice.RemoveLine(lineId);
        foreach (var (product, unit, line) in resolved)
        {
            var quantity = Quantity.FromUnits(line.Quantity);
            var added = invoice.AddLine(
                product.Id, unit.Id, product.Name, quantity, quantity.TimesFactor(unit.ConversionFactor),
                Money.FromPounds(line.UnitPrice), line.DiscountKind,
                ToDiscountRaw(line.DiscountKind, line.DiscountValue),
                line.Description, line.BatchId);
            added.SetUnitSnapshot(await UnitNameAsync(unit, ct), unit.ConversionFactor);
        }
        invoice.SetDiscount(input.InvoiceDiscountKind, ToDiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue));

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
        DocumentStatus? status = null, Guid? customerId = null, DateOnly? from = null, DateOnly? to = null,
        string? numberContains = null, int take = 200, CancellationToken ct = default)
    {
        var list = await invoices.SearchAsync(status, customerId, from, to,
            string.IsNullOrWhiteSpace(numberContains) ? null : numberContains.Trim(), take, ct);
        var parties = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
        return list.Select(i => new InvoiceHistoryRow(
            i.Id, i.Number, i.Date, i.CustomerId,
            i.CustomerId is { } cid && parties.TryGetValue(cid, out var name) ? name : null,
            i.Total, i.PaidAmount, i.Status, DocumentTime.ToLocal(i.Date, i.TimeUtc))).ToList();
    }

    /// <summary>Brief of a customer's latest POSTED invoices (newest first): item count, date, time, total.</summary>
    public async Task<IReadOnlyList<CustomerInvoiceBrief>> GetCustomerInvoiceBriefAsync(
        Guid customerId, int take = 10, CancellationToken ct = default)
    {
        var list = await invoices.SearchAsync(DocumentStatus.Posted, customerId, null, null, null,
            Math.Max(1, take), ct);
        var rows = new List<CustomerInvoiceBrief>();
        foreach (var i in list)
        {
            var full = await invoices.GetWithLinesAsync(i.Id, ct) ?? i;
            rows.Add(new CustomerInvoiceBrief(i.Id, i.Number, i.Date,
                DocumentTime.ToLocal(i.Date, i.TimeUtc), full.Lines.Count, i.Total));
        }
        return rows;
    }

    private readonly Dictionary<Guid, string> _unitNames = new();

    private async Task<string> UnitNameAsync(Domain.Entities.Products.ProductUnit unit, CancellationToken ct)
    {
        if (!_unitNames.TryGetValue(unit.UnitId, out var name))
            _unitNames[unit.UnitId] = name = (await catalog.GetUnitAsync(unit.UnitId, ct))?.Name ?? string.Empty;
        return name;
    }

    private static long ToDiscountRaw(DiscountKind kind, decimal value) => kind switch
    {
        DiscountKind.None => 0,
        // hundredths of a percent
        DiscountKind.Percentage => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        // piastres
        DiscountKind.Amount => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        _ => throw new DomainException($"Unknown discount kind: {kind}")
    };
}
