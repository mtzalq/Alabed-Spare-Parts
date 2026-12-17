using System.Text.Json;
using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Products;
using Alabed.Domain.Entities.Stock;
using Alabed.Domain.Services;

namespace Alabed.Application.Services;

/// <summary>
/// PO-51: diff-based edit of a POSTED sales invoice. Same number, one transaction, stock moved
/// only by the delta (StockGuard on extra quantity), audit with before/after. Stock movements are
/// SaleIssue / SaleReturnReceipt stamped at the edit instant. Everything is validated before any change.
/// </summary>
public class SalesInvoiceEditService(
    ISalesInvoiceRepository invoices,
    IPurchaseInvoiceRepository purchaseInvoices,
    ICatalogRepository catalog,
    IStockRepository stock,
    IPartyPaymentRepository payments,
    ISettingsRepository settings,
    IUnitOfWork uow,
    ISystemClock clock,
    IPostedEditGate gate,
    IAuditLogRepository audit,
    ISalesReturnRepository salesReturns,
    IInstallmentRepository installments,
    IInvoiceRevisionRepository? revisions = null)
{
    public const string StaleMessage = "الفاتورة اتغيرت، افتحها تاني.";
    public const string AuditAction = "SalesInvoice.Edit";

    private static DateTime TokenOf(SalesInvoice i) => i.UpdatedAt ?? i.PostedAt ?? i.CreatedAt;

    public async Task<PostedSalesForEdit> GetPostedForEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
            ?? throw new DomainException("الفاتورة غير موجودة.");
        if (invoice.Status != DocumentStatus.Posted)
            throw new DomainException("التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");
        return new PostedSalesForEdit(invoice, TokenOf(invoice));
    }

    /// <summary>"معدّلة" mark: when a posted invoice was last edited (null = never).</summary>
    public async Task<InvoiceEditMark?> GetEditMarkAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var at = await audit.GetLastActionAtAsync(DocumentKind.SalesInvoice, invoiceId, AuditAction, ct);
        return at is null ? null : new InvoiceEditMark(at.Value);
    }

    /// <summary>Legacy entry (stale-token, no reason, no revision row). New callers use <see cref="EditPostedSalesInvoiceAsync"/>.</summary>
    [Obsolete("Use EditPostedSalesInvoiceAsync: it requires a reason and writes an immutable revision.")]
    public async Task<PostedEditResult> EditPostedAsync(
        Guid invoiceId, EditPostedSalesInput input, DateTime expectedToken, CancellationToken ct = default)
        => (await EditCoreAsync(invoiceId, input, expectedToken, null, null, ct)).Result;

    private async Task<(PostedEditResult Result, int? Revision, Money? Total)> EditCoreAsync(
        Guid invoiceId, EditPostedSalesInput input, DateTime? expectedToken, int? expectedRevision, string? reason, CancellationToken ct)
    {
        var revisionMode = expectedRevision is not null;
        PostedEditResult? result = null;
        int? newRevision = null;
        Money? newTotal = null;
        await gate.RunAsync(async () =>
        {
            var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
                ?? throw new DomainException("الفاتورة غير موجودة.");
            if (invoice.Status == DocumentStatus.Voided)
                throw new PostedEditRefusal(PostedEditRefusalCode.IsVoided, "الفاتورة دي ملغية، مينفعش تتعدل.");
            if (invoice.Status != DocumentStatus.Posted)
                throw new PostedEditRefusal(PostedEditRefusalCode.NotPosted, "التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");
            if (expectedToken is not null && TokenOf(invoice) != expectedToken)
                throw new PostedEditRefusal(PostedEditRefusalCode.StaleRevision, StaleMessage);
            if (revisionMode && await revisions!.GetCurrentRevisionNoAsync(DocumentKind.SalesInvoice, invoice.Id, ct) != expectedRevision)
                throw new PostedEditRefusal(PostedEditRefusalCode.StaleRevision, StaleMessage);
            if (invoice.WarehouseId is null)
                throw new PostedEditRefusal(PostedEditRefusalCode.NoWarehouse, "الفاتورة دي مالهاش مخزن، مينفعش تتعدل.");
            if (input.Lines.Count == 0)
                throw new DomainException("الفاتورة لازم يبقى فيها صنف واحد على الأقل.");
    
            InputGuards.GuardNotes(input.Notes);
            InputGuards.GuardHeaderDiscount(input.InvoiceDiscountKind, input.InvoiceDiscountValue, "خصم الفاتورة");
    
            var warehouseId = invoice.WarehouseId.Value;
            var oldLines = invoice.Lines.ToDictionary(l => l.Id);
            var oldSnapshot = Describe(invoice);
            var zone = await new BusinessDateService(clock, settings).ZoneAsync(ct);
            string? beforeJson = null;
            if (revisionMode)
                beforeJson = InvoiceRevisionDiffer.Serialize(await SnapshotAsync(invoice, ct));
    
            // ---- installments / returns / payments facts ----
            if (installments is not null && (await installments.ListForInvoiceAsync(invoice.Id, ct)).Count > 0)
                throw new PostedEditRefusal(PostedEditRefusalCode.HasInstallments, "الفاتورة دي عليها أقساط، مينفعش تتعدل.");
    
            var postedReturns = salesReturns is null
                ? new List<Alabed.Domain.Entities.Returns.SalesReturn>()
                : (await salesReturns.ListPostedAsync(ct: ct)).Where(r => r.SalesInvoiceId == invoice.Id).ToList();
            var allocated = await payments.GetAllocatedTotalAsync(DocumentKind.SalesInvoice, invoice.Id, ct);
            var hasPayments = !invoice.PaidAmount.IsZero || !allocated.IsZero;
            if (revisionMode && postedReturns.Count > 0)
                throw new PostedEditRefusal(PostedEditRefusalCode.HasReturns, "الفاتورة دي عليها مرتجعات، مينفعش تتعدل.");
    
            if (input.CustomerId != invoice.CustomerId && (hasPayments || postedReturns.Count > 0))
                throw new PostedEditRefusal(PostedEditRefusalCode.CustomerChangeBlocked, "مينفعش تغيّر العميل: الفاتورة عليها دفعات أو مرتجعات.");
    
            // ---- validate the lines and build the planned new state (nothing applied yet) ----
            var seen = new HashSet<Guid>();
            var plan = new List<(EditPostedLineInput In, Product P, ProductUnit U, Quantity Qty, Quantity Base, SalesInvoiceLine? Old)>();
            foreach (var l in input.Lines)
            {
                var product = await catalog.GetProductWithUnitsAsync(l.ProductId, ct)
                    ?? throw new DomainException("الصنف غير موجود.");
                var unit = product.Units.FirstOrDefault(u => u.Id == l.ProductUnitId)
                    ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");
                SalesInvoiceLine? old = null;
                if (l.LineId is { } lid)
                {
                    if (!oldLines.TryGetValue(lid, out old) || !seen.Add(lid))
                        throw new DomainException("سطر غير موجود في الفاتورة.");
                    if (old.ProductId != l.ProductId)
                        throw new DomainException("مينفعش تغيّر الصنف في سطر موجود. امسح السطر وضيف صنف جديد.");
                }
                if (l.BatchId is { } bid)
                {
                    var batch = await stock.GetBatchAsync(bid, ct);
                    if (batch is null || batch.ProductId != product.Id)
                        throw new DomainException("التشغيلة المختارة لا تنتمي للصنف.");
                }
                if (old is null || old.ProductUnitId != l.ProductUnitId)
                {
                    if (!product.IsActive) throw new DomainException("الصنف مؤرشف ولا يمكن بيعه");
                    if (unit.IsArchived)
                        throw new DomainException($"الوحدة المختارة من '{product.Name}' مؤرشفة ولا تصلح للبيع.");
                }
                InputGuards.GuardInvoiceLine(l.Quantity, l.UnitPrice, l.DiscountKind, l.DiscountValue,
                    $"سطر الصنف '{product.Name}'");
                var qty = Quantity.FromUnits(l.Quantity);
                plan.Add((l, product, unit, qty, qty.TimesFactor(old is not null && old.ProductUnitId == unit.Id
                    ? old.UnitConversionFactor ?? unit.ConversionFactor : unit.ConversionFactor), old));
            }
            var removed = invoice.Lines.Where(x => !seen.Contains(x.Id)).ToList();
    
            // ---- returns on changed or removed lines; header discount lock ----
            if (salesReturns is not null)
            {
                foreach (var r in removed)
                    if (!(await salesReturns.GetReturnedBaseQuantityAsync(r.Id, ct)).IsZero)
                        throw new DomainException($"«{r.ProductName}» عليه مرتجع، مينفعش يتمسح.");
                foreach (var x in plan.Where(x => x.Old is not null))
                {
                    var returned = await salesReturns.GetReturnedBaseQuantityAsync(x.Old!.Id, ct);
                    if (returned.IsZero) continue;
                    var changed = x.Old.BatchId != x.In.BatchId || x.Old.ProductUnitId != x.In.ProductUnitId || x.Old.Quantity != x.Qty
                        || x.Old.UnitPrice != Money.FromPounds(x.In.UnitPrice)
                        || x.Old.DiscountKind != x.In.DiscountKind
                        || x.Old.DiscountValue != ToDiscountRaw(x.In.DiscountKind, x.In.DiscountValue);
                    if (changed)
                        throw new DomainException($"«{x.Old.ProductName}» عليه مرتجع، مينفعش يتعدل.");
                }
            }
            var newDiscountRaw = ToDiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue);
            if (postedReturns.Count > 0
                && (input.InvoiceDiscountKind != invoice.DiscountKind || newDiscountRaw != invoice.DiscountValue))
                throw new DomainException("الفاتورة عليها مرتجعات، مينفعش يتغير خصم الفاتورة أو الإجمالي يتأثر.");
    
            if (postedReturns.Count > 0 && invoice.DiscountAmount.IsPositive)
            {
                var orderedOld = invoice.Lines.OrderBy(l => l.LineNo).ToList();
                var oldShares = InvoicePricing.DistributeInvoiceDiscount(invoice.DiscountAmount, orderedOld.Select(l => l.LineTotal).ToList());
                var newTotals = plan.Select(x => InvoicePricing.ComputeLine(x.Qty, Money.FromPounds(x.In.UnitPrice),
                    x.In.DiscountKind, ToDiscountRaw(x.In.DiscountKind, x.In.DiscountValue)).LineTotal).ToList();
                var subtotal = newTotals.Aggregate(Money.Zero,(a,b)=>a+b);
                var newShares = InvoicePricing.DistributeInvoiceDiscount(InvoicePricing.ComputeDiscount(subtotal,input.InvoiceDiscountKind,newDiscountRaw),newTotals);
                for (var n=0;n<orderedOld.Count;n++)
                    if (salesReturns is not null && !(await salesReturns.GetReturnedBaseQuantityAsync(orderedOld[n].Id,ct)).IsZero)
                    {
                        var idx=plan.FindIndex(x=>x.Old?.Id==orderedOld[n].Id);
                        if (idx<0 || oldShares[n]!=newShares[idx])
                            throw new DomainException("الفاتورة عليها مرتجعات، مينفعش يتغير خصم الفاتورة أو الإجمالي يتأثر.");
                    }
            }

            // ---- stock delta per (product, batch) in base units; availability on the extra only ----
            var net = new Dictionary<(Guid Product, Guid? Batch), long>();
            void Add(Guid p, Guid? b, long q) { net.TryGetValue((p, b), out var v); net[(p, b)] = v + q; }
            foreach (var r in removed) Add(r.ProductId, r.BatchId, -r.BaseQuantity.Thousandths);
            foreach (var x in plan)
            {
                if (x.Old is not null) Add(x.Old.ProductId, x.Old.BatchId, -x.Old.BaseQuantity.Thousandths);
                Add(x.P.Id, x.In.BatchId, x.Base.Thousandths);
            }
    
            var costing = await new SettingsService(settings).CostingMethodAsync(ct);
            var guard = new StockGuard();
            var movementsByProduct = new Dictionary<Guid, IReadOnlyList<StockMovement>>();
            async Task<IReadOnlyList<StockMovement>> MovementsAsync(Guid p)
            {
                if (!movementsByProduct.TryGetValue(p, out var m))
                    movementsByProduct[p] = m = await stock.GetMovementsAsync(p, warehouseId, ct);
                return m;
            }
    
            var names = plan.GroupBy(x => x.P.Id).ToDictionary(g => g.Key, g => g.First().P.Name);
            foreach (var r in removed) names.TryAdd(r.ProductId, r.ProductName);
            var writes = new List<(Guid Product, Guid? Batch, Guid LineId, long Qty, Money? Cost, Money? Amount, Guid? Layer)>();
            var warnings = new List<PostingWarning>();
            foreach (var ((productId, batchId), qty) in net.Where(kv => kv.Value > 0))
            {
                var mv = await MovementsAsync(productId);
                try
                {
                    guard.EnsureCanIssue(mv, productId, batchId, Quantity.FromThousandths(qty), names[productId], sale: true);
                }
                catch (DomainException ex) when (ex is not PostedEditRefusal)
                {
                    throw new PostedEditRefusal(PostedEditRefusalCode.WouldGoNegativeStock, ex.Message, names[productId],
                        Quantity.FromThousandths(Math.Max(0, guard.FreeThousandths(mv, productId, batchId))));
                }
            }

            async Task PlanWrite(Guid product, Guid? batch, Guid line, long qty)
            {
                if (qty == 0) return;
                var m = await MovementsAsync(product);
                if (m.Any(v => v.SourceDocType == DocumentKind.SalesInvoice && v.SourceDocId == invoice.Id && v.SourceLineId is null))
                    throw new DomainException(SalesLineCost.AmbiguousMessage);
                Money? cost; Money? amount = null;
                if (qty > 0)
                {
                    // The pool knows the exact value of what it gives out. Stamp that share, never the rounded
                    // unit price times the quantity: on a fractional unit cost the two differ by piastres on
                    // every increase (the DEF-8 shape, on the sales-edit side).
                    var used = writes.Where(w => w.Qty < 0).Select(w => new StockMovement(w.Product, warehouseId, w.Batch,
                        Quantity.FromThousandths(-w.Qty), w.Cost, StockMovementType.SaleReturnReceipt,
                        DocumentKind.SalesInvoice, invoice.Id, clock.UtcNow, clock.UtcNow, w.LineId, w.Amount, w.Layer));
                    amount = StockLedger.ExactOutgoingAmount(m.Concat(used).ToList(), Quantity.FromThousandths(qty), out var exactUnit);
                    var fellBack = false;
                    cost = exactUnit ?? StockLedger.CurrentUnitCostWithFallback(m, costing, out fellBack);
                    if ((cost is null || fellBack) && !warnings.Contains(PostingWarning.CostUnknown))
                        warnings.Add(PostingWarning.CostUnknown);
                }
                else
                {
                    var used = writes.Where(w=>w.Qty<0).Select(w=>new StockMovement(w.Product,warehouseId,w.Batch,
                        Quantity.FromThousandths(-w.Qty),w.Cost,StockMovementType.SaleReturnReceipt,
                        DocumentKind.SalesInvoice,invoice.Id,clock.UtcNow,clock.UtcNow,w.LineId,w.Amount,w.Layer));
                    foreach (var part in SalesLineCost.Allocate(m.Concat(used).ToList(),invoice.Id,line,Quantity.FromThousandths(-qty)))
                        writes.Add((product,batch,line,-part.Quantity.Thousandths,part.UnitCost,part.Amount,part.LayerId));
                    return;
                }
                writes.Add((product, batch, line, qty, cost, amount ?? cost?.Times(Quantity.FromThousandths(-qty)), null));
            }
            foreach (var r in removed)
                await PlanWrite(r.ProductId, r.BatchId, r.Id, -r.BaseQuantity.Thousandths);
            foreach (var x in plan.Where(x => x.Old is not null))
            {
                if (x.Old!.BatchId == x.In.BatchId)
                    await PlanWrite(x.P.Id, x.In.BatchId, x.Old.Id, x.Base.Thousandths - x.Old.BaseQuantity.Thousandths);
                else
                {
                    await PlanWrite(x.P.Id, x.Old.BatchId, x.Old.Id, -x.Old.BaseQuantity.Thousandths);
                    await PlanWrite(x.P.Id, x.In.BatchId, x.Old.Id, x.Base.Thousandths);
                }
            }

            Money? creditBalance = null;
            var customer = input.CustomerId is null ? null : await catalog.GetPartyAsync(input.CustomerId.Value, ct);
            if (customer?.CreditLimit is not null)
                creditBalance = await new PartyLedgerService(catalog, invoices, purchaseInvoices, payments).GetBalanceAsync(customer.Id, ct);

            // ---- apply ----
            var oldTotal = invoice.Total;
            var oldCustomerId = invoice.CustomerId;
            invoice.EditPostedHeader(input.Date, input.Time is null ? null : DocumentTime.ToUtc(input.Date, input.Time, clock.UtcNow, await new BusinessDateService(clock, settings).ZoneAsync(ct)),
                input.CustomerId, input.PriceListId, invoice.WarehouseId, input.DueDate, input.Notes);
            foreach (var r in removed) invoice.RemovePostedLine(r.Id);
            foreach (var x in plan)
            {
                var raw = ToDiscountRaw(x.In.DiscountKind, x.In.DiscountValue);
                if (x.Old is null)
                {
                    var added = invoice.AddPostedLine(x.P.Id, x.U.Id, x.P.Name, x.Qty, x.Base,
                        Money.FromPounds(x.In.UnitPrice), x.In.DiscountKind, raw, x.In.Description, x.In.BatchId);
                    added.SetUnitSnapshot(await UnitNameAsync(x.U, ct), x.U.ConversionFactor);
                    await PlanWrite(x.P.Id, x.In.BatchId, added.Id, x.Base.Thousandths);
                }
                else
                {
                    invoice.EditPostedLine(x.Old.Id, x.U.Id, x.Qty, x.Base, Money.FromPounds(x.In.UnitPrice),
                        x.In.DiscountKind, raw, x.In.Description, x.In.BatchId,
                        x.U.Id != x.Old.ProductUnitId ? await UnitNameAsync(x.U, ct) : null,
                        x.U.Id != x.Old.ProductUnitId ? x.U.ConversionFactor : null);
                }
            }
            invoice.SetPostedDiscount(input.InvoiceDiscountKind, newDiscountRaw);
    
            if (invoice.Total < invoice.PaidAmount || invoice.Total < allocated)
                throw new PostedEditRefusal(PostedEditRefusalCode.PaidExceedsTotal, "الإجمالي الجديد أقل من المدفوع على الفاتورة، مينفعش.");
            invoice.ApplyPaymentState(invoice.PaidAmount);
    
            // warnings on the NEW state (same objects posting returns)
            foreach (var x in plan)
            {
                var movements = await MovementsAsync(x.P.Id);
                var cost = StockLedger.CurrentUnitCostWithFallback(movements, costing, out _);
                if (cost is not null && Money.AverageOf(Money.FromPounds(x.In.UnitPrice).Times(x.Qty), x.Base) < cost.Value
                    && !warnings.Contains(PostingWarning.SaleBelowCost))
                    warnings.Add(PostingWarning.SaleBelowCost);
            }
            if (invoice.Total > oldTotal && invoice.CustomerId is not null)
            {
                if (customer?.CreditLimit is not null && creditBalance is not null)
                {
                    var increase = invoice.CustomerId == input.CustomerId && input.CustomerId == oldCustomerId
                        ? invoice.Total - oldTotal : invoice.Total;
                    if (creditBalance.Value + increase > customer.CreditLimit.Value)
                        warnings.Add(PostingWarning.CreditLimitExceeded);
                }
            }
    
            var now = clock.UtcNow;
            invoice.MarkEdited(now > TokenOf(invoice) ? now : TokenOf(invoice).AddTicks(1));
            var newSnapshot = Describe(invoice);
    
            {
                foreach (var w in writes)
                    await stock.AddMovementAsync(new StockMovement(
                        w.Product, warehouseId, w.Batch, Quantity.FromThousandths(-w.Qty), w.Cost,
                        w.Qty > 0 ? StockMovementType.SaleIssue : StockMovementType.SaleReturnReceipt,
                        DocumentKind.SalesInvoice, invoice.Id, now, invoice.UpdatedAt!.Value, sourceLineId: w.LineId, costAmount: w.Amount, costLayerId: w.Layer, businessDate: invoice.Date, isCancellation: false), ct);
                if (revisionMode)
                {
                    var rev = await revisions!.GetCurrentRevisionNoAsync(DocumentKind.SalesInvoice, invoice.Id, ct) + 1;
                    var afterJson = InvoiceRevisionDiffer.Serialize(await SnapshotAsync(invoice, ct));
                    var effect = InvoiceRevisionDiffer.Serialize(writes.Select(w => new StockEffectEntry(w.Product, w.Batch, w.LineId, w.Qty, w.Cost?.Piastres)).ToList());
                    await revisions.AddAsync(new InvoiceRevision(DocumentKind.SalesInvoice, invoice.Id, rev, now,
                        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), zone), zone.Id,
                        reason!, invoice.Total.Piastres, beforeJson!, afterJson, effect), ct);
                    newRevision = rev;
                }
                newTotal = invoice.Total;
                await audit.AddAsync(new AuditLog(now, AuditAction, documentKind: DocumentKind.SalesInvoice,
                    documentId: invoice.Id, reason: $"قبل: {oldSnapshot}\nبعد: {newSnapshot}\nالتكلفة: {JsonSerializer.Serialize(writes.Select(w => new { w.Product, w.Batch, w.LineId, w.Qty, w.Cost, w.Amount, w.Layer }))}"), ct);
                await uow.SaveChangesAsync(ct);
            }
    
            result = new PostedEditResult(warnings);
        }, ct);
        return (result!, newRevision, newTotal);
    }

    private async Task<InvoiceSnapshot> SnapshotAsync(SalesInvoice i, CancellationToken ct)
    {
        string? partyName = null;
        if (i.CustomerId is { } cid) partyName = (await catalog.GetPartyAsync(cid, ct))?.Name;
        return new InvoiceSnapshot(1, i.Number, i.Date.ToString("yyyy-MM-dd"), i.TimeUtc?.ToString("HH:mm"),
            i.CustomerId, partyName, i.PriceListId, i.WarehouseId, i.DueDate?.ToString("yyyy-MM-dd"), i.Notes,
            (int)i.DiscountKind, i.DiscountValue, i.Subtotal.Piastres, i.DiscountAmount.Piastres, i.Total.Piastres, i.PaidAmount.Piastres,
            i.Lines.OrderBy(l => l.LineNo).Select(l => new SnapLine(l.Id, l.LineNo, l.ProductId, l.ProductName, l.ProductUnitId,
                l.UnitName ?? string.Empty, l.Quantity.Thousandths, l.BaseQuantity.Thousandths, l.UnitPrice.Piastres,
                (int)l.DiscountKind, l.DiscountValue, l.LineTotal.Piastres, l.Description, l.BatchId)).ToList());
    }

    // ================= revision-aware API (the one the UI calls) =================

    /// <summary>Cheap early check for the edit button. Same refusals the submit would give (stale/stock/paid checks only happen at submit).</summary>
    public async Task<EditEligibility> CanEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct);
        if (invoice is null) return Deny(PostedEditRefusalCode.NotFound, "الفاتورة غير موجودة.");
        if (invoice.Status == DocumentStatus.Voided) return Deny(PostedEditRefusalCode.IsVoided, "الفاتورة دي ملغية، مينفعش تتعدل.");
        if (invoice.Status != DocumentStatus.Posted)
            return Deny(PostedEditRefusalCode.NotPosted, "التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");
        if (invoice.WarehouseId is null) return Deny(PostedEditRefusalCode.NoWarehouse, "الفاتورة دي مالهاش مخزن، مينفعش تتعدل.");
        if (installments is not null && (await installments.ListForInvoiceAsync(invoice.Id, ct)).Count > 0)
            return Deny(PostedEditRefusalCode.HasInstallments, "الفاتورة دي عليها أقساط، مينفعش تتعدل.");
        if (salesReturns is not null && (await salesReturns.ListPostedAsync(ct: ct)).Any(r => r.SalesInvoiceId == invoice.Id))
            return Deny(PostedEditRefusalCode.HasReturns, "الفاتورة دي عليها مرتجعات، مينفعش تتعدل.");
        return new EditEligibility(true, null, null);
    }

    private static EditEligibility Deny(PostedEditRefusalCode code, string message) => new(false, code, message);

    /// <summary>Opens a posted invoice (same entity shape as the draft detail) with its revision number and eligibility. Never throws for an ineligible invoice.</summary>
    public async Task<PostedSalesInvoiceForEdit> LoadPostedSalesInvoiceForEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct) ?? throw new DomainException("الفاتورة غير موجودة.");
        var eligibility = await CanEditAsync(invoiceId, ct);
        var rev = await RequireRevisions().GetCurrentRevisionNoAsync(DocumentKind.SalesInvoice, invoiceId, ct);
        return new PostedSalesInvoiceForEdit(invoice, rev, TokenOf(invoice), eligibility);
    }

    private IInvoiceRevisionRepository RequireRevisions() =>
        revisions ?? throw new InvalidOperationException("IInvoiceRevisionRepository is not registered.");

    /// <summary>Edits a posted sales invoice by delta and writes immutable revision N+1. Refusals come back typed and change nothing.</summary>
    public async Task<PostedEditOutcome> EditPostedSalesInvoiceAsync(
        Guid invoiceId, EditPostedSalesInput input, string reason, int expectedRevision, CancellationToken ct = default)
    {
        RequireRevisions();
        if (string.IsNullOrWhiteSpace(reason))
            return Refused(PostedEditRefusalCode.ReasonRequired, "لازم تكتب سبب التعديل.");
        if (reason.Trim().Length > 500)
            return Refused(PostedEditRefusalCode.Invalid, "سبب التعديل أطول من 500 حرف.");
        try
        {
            var (res, rev, total) = await EditCoreAsync(invoiceId, input, null, expectedRevision, reason.Trim(), ct);
            return new PostedEditOutcome(true, rev, total, res.Warnings, null);
        }
        catch (PostedEditRefusal r)
        {
            return new PostedEditOutcome(false, null, null, [], new PostedEditRefusalInfo(r.Code, r.Message, r.ProductName, r.AvailableQuantity));
        }
        catch (DomainException d)
        {
            return Refused(PostedEditRefusalCode.Invalid, d.Message);
        }
    }

    private static PostedEditOutcome Refused(PostedEditRefusalCode code, string message) =>
        new(false, null, null, [], new PostedEditRefusalInfo(code, message));

    /// <summary>Print footer label for the invoice: null when never edited, otherwise «معدّلة (تعديل رقم N)».</summary>
    public async Task<string?> GetRevisionLabelAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var n = await RequireRevisions().GetCurrentRevisionNoAsync(DocumentKind.SalesInvoice, invoiceId, ct);
        return InvoiceRevisionLabel.For(n);
    }

    private InvoiceRevisionQueries Queries() => new(RequireRevisions(), clock, settings);

    /// <summary>Revision 0 (original posting) then 1..N.</summary>
    public async Task<IReadOnlyList<InvoiceRevisionSummary>> ListRevisionsAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct) ?? throw new DomainException("الفاتورة غير موجودة.");
        return await Queries().ListAsync(DocumentKind.SalesInvoice, invoiceId, invoice.PostedAt ?? invoice.CreatedAt, invoice.Total.Piastres, ct);
    }

    /// <summary>Diff of revision N against N-1 (revision 0: every line Added, no header changes). Computed here, never by the UI.</summary>
    public async Task<InvoiceRevisionDiff> GetRevisionDiffAsync(Guid invoiceId, int revisionNo, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct) ?? throw new DomainException("الفاتورة غير موجودة.");
        return await Queries().DiffAsync(DocumentKind.SalesInvoice, invoiceId, revisionNo, invoice.PostedAt ?? invoice.CreatedAt,
            invoice.Total.Piastres, () => SnapshotAsync(invoice, ct), ct);
    }

    private static string Describe(SalesInvoice i)
    {
        return JsonSerializer.Serialize(new {
            i.Id, i.Number, i.Date, i.TimeUtc, i.CustomerId, i.PriceListId, i.WarehouseId,
            i.DueDate, i.Notes, i.DiscountKind, i.DiscountValue, i.Total, i.PaidAmount,
            Lines = i.Lines.OrderBy(l => l.LineNo).Select(l => new {
                l.Id, l.ProductId, l.ProductName, l.ProductUnitId, l.UnitName, l.UnitConversionFactor,
                l.Quantity, l.BaseQuantity, l.UnitPrice, l.DiscountKind, l.DiscountValue,
                l.LineTotal, l.Description, l.BatchId }) });
    }

    private readonly Dictionary<Guid, string> _unitNames = new();
    private async Task<string> UnitNameAsync(ProductUnit unit, CancellationToken ct)
    {
        if (!_unitNames.TryGetValue(unit.UnitId, out var name))
            _unitNames[unit.UnitId] = name = (await catalog.GetUnitAsync(unit.UnitId, ct))?.Name ?? string.Empty;
        return name;
    }

    private static long ToDiscountRaw(DiscountKind kind, decimal value) => kind switch
    {
        DiscountKind.None => 0,
        DiscountKind.Percentage => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        DiscountKind.Amount => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        _ => throw new DomainException($"Unknown discount kind: {kind}")
    };
}
