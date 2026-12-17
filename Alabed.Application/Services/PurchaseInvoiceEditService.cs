using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Invoices;
using Alabed.Domain.Entities.Stock;

namespace Alabed.Application.Services;

/// <summary>
/// Edit of a POSTED purchase invoice with an immutable revision per edit (same contract shapes as sales).
/// Supported v1: header (date, supplier when nothing was paid, supplier invoice number, due date, notes), other charges,
/// invoice discount, quantity INCREASE on a kept line and added lines. Stock moves only by the delta, at the line's own unit cost.
/// Refused with UnsupportedStockChange (never silently repaired): quantity decrease, line removal, and any change of price,
/// line discount, unit or batch, because those need the already-received goods valued again.
/// </summary>
public class PurchaseInvoiceEditService(
    IPurchaseInvoiceRepository invoices,
    ICatalogRepository catalog,
    IStockRepository stock,
    IPartyPaymentRepository payments,
    ISettingsRepository settings,
    IUnitOfWork uow,
    ISystemClock clock,
    IPostedEditGate gate,
    IAuditLogRepository audit,
    IPurchaseReturnRepository purchaseReturns,
    IInvoiceRevisionRepository revisions)
{
    public const string StaleMessage = "الفاتورة اتغيرت، افتحها تاني.";
    public const string AuditAction = "PurchaseInvoice.Edit";

    private InvoiceRevisionQueries Queries() => new(revisions, clock, settings);

    private async Task<InvoiceSnapshot> SnapshotAsync(PurchaseInvoice i, CancellationToken ct)
    {
        string? name = null;
        if (i.SupplierId is { } sid) name = (await catalog.GetPartyAsync(sid, ct))?.Name;
        return new InvoiceSnapshot(1, i.Number, i.Date.ToString("yyyy-MM-dd"), i.TimeUtc?.ToString("HH:mm"),
            i.SupplierId, name, null, i.WarehouseId, i.DueDate?.ToString("yyyy-MM-dd"), i.Notes,
            (int)i.DiscountKind, i.DiscountValue, i.Subtotal.Piastres, i.DiscountAmount.Piastres, i.GrandTotal.Piastres, i.PaidAmount.Piastres,
            i.Lines.OrderBy(l => l.LineNo).Select(l => new SnapLine(l.Id, l.LineNo, l.ProductId, l.ProductName, l.ProductUnitId,
                l.UnitName ?? string.Empty, l.Quantity.Thousandths, l.BaseQuantity.Thousandths, l.UnitCost.Piastres,
                (int)l.DiscountKind, l.DiscountValue, l.LineTotal.Piastres, l.Description, l.BatchId)).ToList(),
            i.OtherCharges.Piastres, i.SupplierInvoiceNumber, true);
    }

    public async Task<EditEligibility> CanEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct);
        if (invoice is null) return Deny(PostedEditRefusalCode.NotFound, "الفاتورة غير موجودة.");
        if (invoice.Status == DocumentStatus.Voided) return Deny(PostedEditRefusalCode.IsVoided, "الفاتورة دي ملغية، مينفعش تتعدل.");
        if (invoice.Status != DocumentStatus.Posted) return Deny(PostedEditRefusalCode.NotPosted, "التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");
        if (invoice.WarehouseId is null) return Deny(PostedEditRefusalCode.NoWarehouse, "الفاتورة دي مالهاش مخزن، مينفعش تتعدل.");
        if ((await purchaseReturns.ListPostedAsync(ct: ct)).Any(r => r.PurchaseInvoiceId == invoice.Id))
            return Deny(PostedEditRefusalCode.HasReturns, "الفاتورة دي عليها مرتجعات، مينفعش تتعدل.");
        return new EditEligibility(true, null, null);
    }

    private static EditEligibility Deny(PostedEditRefusalCode c, string m) => new(false, c, m);

    public async Task<PostedPurchaseInvoiceForEdit> LoadPostedPurchaseInvoiceForEditAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var invoice = await invoices.GetWithLinesAsync(invoiceId, ct) ?? throw new DomainException("الفاتورة غير موجودة.");
        return new PostedPurchaseInvoiceForEdit(invoice, await revisions.GetCurrentRevisionNoAsync(DocumentKind.PurchaseInvoice, invoiceId, ct),
            await CanEditAsync(invoiceId, ct));
    }

    /// <summary>E3 for purchases: when a posted purchase invoice was last edited (null = never), from the
    /// audit log. Same shape as the sales mark, so a print or a list can label both sides identically.</summary>
    public async Task<InvoiceEditMark?> GetEditMarkAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var at = await audit.GetLastActionAtAsync(DocumentKind.PurchaseInvoice, invoiceId, AuditAction, ct);
        return at is null ? null : new InvoiceEditMark(at.Value);
    }

    public async Task<string?> GetRevisionLabelAsync(Guid invoiceId, CancellationToken ct = default) =>
        InvoiceRevisionLabel.For(await revisions.GetCurrentRevisionNoAsync(DocumentKind.PurchaseInvoice, invoiceId, ct));

    public async Task<IReadOnlyList<InvoiceRevisionSummary>> ListRevisionsAsync(Guid invoiceId, CancellationToken ct = default)
    {
        var i = await invoices.GetWithLinesAsync(invoiceId, ct) ?? throw new DomainException("الفاتورة غير موجودة.");
        return await Queries().ListAsync(DocumentKind.PurchaseInvoice, invoiceId, i.PostedAt ?? i.CreatedAt, i.GrandTotal.Piastres, ct);
    }

    public async Task<InvoiceRevisionDiff> GetRevisionDiffAsync(Guid invoiceId, int revisionNo, CancellationToken ct = default)
    {
        var i = await invoices.GetWithLinesAsync(invoiceId, ct) ?? throw new DomainException("الفاتورة غير موجودة.");
        return await Queries().DiffAsync(DocumentKind.PurchaseInvoice, invoiceId, revisionNo, i.PostedAt ?? i.CreatedAt,
            i.GrandTotal.Piastres, () => SnapshotAsync(i, ct), ct);
    }

    private static PostedEditOutcome Refused(PostedEditRefusalCode c, string m) => new(false, null, null, [], new PostedEditRefusalInfo(c, m));

    public async Task<PostedEditOutcome> EditPostedPurchaseInvoiceAsync(
        Guid invoiceId, EditPostedPurchaseInput input, string reason, int expectedRevision, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) return Refused(PostedEditRefusalCode.ReasonRequired, "لازم تكتب سبب التعديل.");
        if (reason.Trim().Length > 500) return Refused(PostedEditRefusalCode.Invalid, "سبب التعديل أطول من 500 حرف.");
        int? newRev = null; Money? newTotal = null;
        try
        {
            await gate.RunAsync(async () =>
            {
                var invoice = await invoices.GetWithLinesAsync(invoiceId, ct)
                    ?? throw new PostedEditRefusal(PostedEditRefusalCode.NotFound, "الفاتورة غير موجودة.");
                if (invoice.Status == DocumentStatus.Voided) throw new PostedEditRefusal(PostedEditRefusalCode.IsVoided, "الفاتورة دي ملغية، مينفعش تتعدل.");
                if (invoice.Status != DocumentStatus.Posted) throw new PostedEditRefusal(PostedEditRefusalCode.NotPosted, "التعديل على الفواتير المرحلة بس. المسودات تتعدل من شاشة المسودات.");
                if (await revisions.GetCurrentRevisionNoAsync(DocumentKind.PurchaseInvoice, invoice.Id, ct) != expectedRevision)
                    throw new PostedEditRefusal(PostedEditRefusalCode.StaleRevision, StaleMessage);
                if (invoice.WarehouseId is null) throw new PostedEditRefusal(PostedEditRefusalCode.NoWarehouse, "الفاتورة دي مالهاش مخزن، مينفعش تتعدل.");
                if ((await purchaseReturns.ListPostedAsync(ct: ct)).Any(r => r.PurchaseInvoiceId == invoice.Id))
                    throw new PostedEditRefusal(PostedEditRefusalCode.HasReturns, "الفاتورة دي عليها مرتجعات، مينفعش تتعدل.");
                if (input.Lines.Count == 0) throw new DomainException("الفاتورة لازم يبقى فيها صنف واحد على الأقل.");

                InputGuards.GuardNotes(input.Notes);
                InputGuards.GuardHeaderDiscount(input.InvoiceDiscountKind, input.InvoiceDiscountValue, "خصم الفاتورة");
                InputGuards.RequireNonNegativePounds(input.OtherCharges, "المصاريف الإضافية");

                var warehouseId = invoice.WarehouseId.Value;
                var zone = await new BusinessDateService(clock, settings).ZoneAsync(ct);
                var beforeJson = InvoiceRevisionDiffer.Serialize(await SnapshotAsync(invoice, ct));
                var allocated = await payments.GetAllocatedTotalAsync(DocumentKind.PurchaseInvoice, invoice.Id, ct);
                var hasPayments = !invoice.PaidAmount.IsZero || !allocated.IsZero;
                if (input.SupplierId != invoice.SupplierId && hasPayments)
                    throw new PostedEditRefusal(PostedEditRefusalCode.CustomerChangeBlocked, "مينفعش تغيّر المورد: الفاتورة عليها دفعات.");

                var oldCosts = PurchaseInvoiceService.LineCosts(invoice);
                var oldCostByLine = invoice.Lines.Select((l, i) => (l.Id, Cost: oldCosts[i])).ToDictionary(x => x.Id, x => x.Cost);
                var oldLines = invoice.Lines.ToDictionary(l => l.Id);
                var seen = new HashSet<Guid>();
                var increases = new List<(PurchaseInvoiceLine Line, EditPostedPurchaseLineInput In, Quantity Qty, Quantity Base, Money Unit, Money NewLineTotal)>();
                var additions = new List<(EditPostedPurchaseLineInput In, Domain.Entities.Products.Product P, Domain.Entities.Products.ProductUnit U, Quantity Qty, Quantity Base)>();
                var keptSame = new List<(PurchaseInvoiceLine Line, EditPostedPurchaseLineInput In)>();
                foreach (var l in input.Lines)
                {
                    var product = await catalog.GetProductWithUnitsAsync(l.ProductId, ct) ?? throw new DomainException("الصنف غير موجود.");
                    var unit = product.Units.FirstOrDefault(u => u.Id == l.ProductUnitId) ?? throw new DomainException("الوحدة المختارة لا تنتمي للصنف.");
                    InputGuards.GuardInvoiceLine(l.Quantity, l.UnitPrice, l.DiscountKind, l.DiscountValue, $"سطر الصنف '{product.Name}'");
                    var qty = Quantity.FromUnits(l.Quantity);
                    if (l.LineId is { } lid)
                    {
                        if (!oldLines.TryGetValue(lid, out var old) || !seen.Add(lid)) throw new DomainException("سطر غير موجود في الفاتورة.");
                        if (old.ProductId != l.ProductId) throw new DomainException("مينفعش تغيّر الصنف في سطر موجود. امسح السطر وضيف صنف جديد.");
                        var rawDisc = DiscountRaw(l.DiscountKind, l.DiscountValue);
                        if (old.ProductUnitId != l.ProductUnitId || old.UnitCost != Money.FromPounds(l.UnitPrice)
                            || old.DiscountKind != l.DiscountKind || old.DiscountValue != rawDisc
                            || !string.Equals(old.BatchNo ?? "", l.BatchNo?.Trim() ?? "", StringComparison.Ordinal) || old.ExpiryDate != l.ExpiryDate)
                            throw new PostedEditRefusal(PostedEditRefusalCode.UnsupportedStockChange,
                                $"«{old.ProductName}»: تغيير السعر أو الخصم أو الوحدة أو التشغيلة في فاتورة شراء مرحلة مش مدعوم. الغي الفاتورة وسجلها من جديد.");
                        if (qty < old.Quantity)
                            throw new PostedEditRefusal(PostedEditRefusalCode.UnsupportedStockChange,
                                $"«{old.ProductName}»: تقليل الكمية في فاتورة شراء مرحلة مش مدعوم. الغي الفاتورة وسجلها من جديد.");
                        if (qty == old.Quantity) { keptSame.Add((old, l)); continue; }
                        var baseQty = qty.TimesFactor(old.UnitConversionFactor ?? unit.ConversionFactor);
                        var (_, _, lineTotal) = Alabed.Domain.Services.InvoicePricing.ComputeLine(qty, old.UnitCost, old.DiscountKind, old.DiscountValue);
                        var newUnit = Money.AverageOf(lineTotal, baseQty);
                        if (newUnit != PurchaseInvoiceService.BaseUnitCost(old))
                            throw new PostedEditRefusal(PostedEditRefusalCode.UnsupportedStockChange,
                                $"«{old.ProductName}»: زيادة الكمية هتغيّر تكلفة الوحدة (خصم بمبلغ ثابت أو تقريب). مش مدعوم. الغي الفاتورة وسجلها من جديد.");
                        increases.Add((old, l, qty, baseQty, newUnit, lineTotal));
                    }
                    else
                    {
                        if (!product.IsActive) throw new DomainException("الصنف مؤرشف ولا يمكن شراؤه.");
                        if (unit.IsArchived) throw new DomainException($"الوحدة المختارة من '{product.Name}' مؤرشفة ولا تصلح للشراء.");
                        if (product.TracksExpiry && string.IsNullOrWhiteSpace(l.BatchNo))
                            throw new DomainException($"Batch number and expiry are required for tracked product '{product.Name}' (PO-01).");
                        additions.Add((l, product, unit, qty, qty.TimesFactor(unit.ConversionFactor)));
                    }
                }
                // Review item D: a header discount / other charges are spread into every line's stamped cost, so while
                // either exists (before or after) a change that moves stock or the header amounts would restate old receipts.
                var newDiscRaw = DiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue);
                var headerCostBefore = !invoice.DiscountAmount.IsZero || !invoice.OtherCharges.IsZero;
                var headerCostAfter = input.OtherCharges != 0m || input.InvoiceDiscountKind != DiscountKind.None && newDiscRaw != 0;
                var headerCostChanged = invoice.DiscountKind != input.InvoiceDiscountKind || invoice.DiscountValue != newDiscRaw
                    || invoice.OtherCharges != Money.FromPounds(input.OtherCharges);
                if ((headerCostBefore || headerCostAfter) && (headerCostChanged || increases.Count > 0 || additions.Count > 0))
                    throw new PostedEditRefusal(PostedEditRefusalCode.UnsupportedStockChange,
                        "الفاتورة فيها خصم فاتورة أو مصاريف إضافية داخلة في تكلفة الأصناف، فتعديل الكميات أو الأصناف أو الخصم أو المصاريف مش مدعوم. الغي الفاتورة وسجلها من جديد.");
                var removed = invoice.Lines.Where(x => !seen.Contains(x.Id)).ToList();
                if (removed.Count > 0)
                    throw new PostedEditRefusal(PostedEditRefusalCode.UnsupportedStockChange,
                        $"«{removed[0].ProductName}»: مسح سطر من فاتورة شراء مرحلة مش مدعوم. الغي الفاتورة وسجلها من جديد.");

                // ---- link the original receipts to their lines (metadata only) so void and later edits match by line ----
                var trackInv = await new SettingsService(settings).TrackInventoryAsync(ct);
                if (trackInv)
                {
                    var used = new HashSet<Guid>();
                    foreach (var line in invoice.Lines)
                    {
                        var pool = await stock.GetMovementsAsync(line.ProductId, warehouseId, ct);
                        if (pool.Any(m => m.SourceDocType == DocumentKind.PurchaseInvoice && m.SourceDocId == invoice.Id && m.SourceLineId == line.Id)) continue;
                        var match = pool.FirstOrDefault(m => m.SourceDocType == DocumentKind.PurchaseInvoice && m.SourceDocId == invoice.Id
                            && m.MovementType == StockMovementType.PurchaseReceipt && m.SourceLineId is null && !used.Contains(m.Id)
                            && m.BatchId == line.BatchId && m.BaseQuantity == line.BaseQuantity && m.CostAmount == oldCostByLine[line.Id]);
                        if (match is null)
                            throw new PostedEditRefusal(PostedEditRefusalCode.UnsupportedStockChange,
                                $"«{line.ProductName}»: حركة المخزن الأصلية للصنف مش مطابقة للفاتورة، مينفعش تتعدل. الغي الفاتورة وسجلها من جديد.");
                        used.Add(match.Id);
                        match.LinkSourceLine(line.Id);
                    }
                }

                // ---- apply ----
                var now = clock.UtcNow;
                invoice.EditPostedHeader(input.Date, input.Time is null ? null : DocumentTime.ToUtc(input.Date, input.Time, now, zone),
                    input.SupplierId, input.SupplierInvoiceNumber, input.DueDate, input.Notes);
                var track = await new SettingsService(settings).TrackInventoryAsync(ct);
                var stockEffect = new List<StockEffectEntry>();
                async Task Receive(PurchaseInvoiceLine line, Quantity baseQty, Money unit, Money amount)
                {
                    stockEffect.Add(new StockEffectEntry(line.ProductId, line.BatchId, line.Id, -baseQty.Thousandths, unit.Piastres));
                    if (!track) return;
                    await stock.AddMovementAsync(new StockMovement(line.ProductId, warehouseId, line.BatchId, baseQty, unit,
                        StockMovementType.PurchaseReceipt, DocumentKind.PurchaseInvoice, invoice.Id, now, now,
                        costAmount: amount, sourceLineId: line.Id, businessDate: invoice.Date, isCancellation: false), ct);
                }
                foreach (var x in increases)
                {
                    var delta = x.Base - x.Line.BaseQuantity;
                    var deltaCost = x.NewLineTotal - x.Line.LineTotal;      // before the line is updated
                    invoice.EditPostedLineQuantity(x.Line.Id, x.Qty, x.Base, x.In.Description);
                    await Receive(x.Line, delta, x.Unit, deltaCost);
                }
                foreach (var x in keptSame)
                    invoice.EditPostedLineQuantity(x.Line.Id, x.Line.Quantity, x.Line.BaseQuantity, x.In.Description);
                foreach (var x in additions)
                {
                    var added = invoice.AddPostedLine(x.P.Id, x.U.Id, x.P.Name, x.Qty, x.Base, Money.FromPounds(x.In.UnitPrice),
                        x.In.DiscountKind, DiscountRaw(x.In.DiscountKind, x.In.DiscountValue), x.In.Description, x.In.BatchNo, x.In.ExpiryDate);
                    var uname = (await catalog.GetUnitAsync(x.U.UnitId, ct))?.Name ?? string.Empty;
                    added.SetUnitSnapshot(uname, x.U.ConversionFactor);
                    if (track && !string.IsNullOrWhiteSpace(added.BatchNo))
                    {
                        var batch = await stock.FindBatchAsync(added.ProductId, added.BatchNo, ct);
                        if (batch is null) { batch = new StockBatch(added.ProductId, added.BatchNo, added.ExpiryDate, now); await stock.AddBatchAsync(batch, ct); }
                        else if (added.ExpiryDate is not null && batch.ExpiryDate != added.ExpiryDate) batch.UpdateExpiry(added.ExpiryDate);
                        added.AssignBatch(batch.Id);
                    }
                    await Receive(added, added.BaseQuantity, PurchaseInvoiceService.BaseUnitCost(added), added.LineTotal);
                }
                invoice.SetPostedDiscount(input.InvoiceDiscountKind, DiscountRaw(input.InvoiceDiscountKind, input.InvoiceDiscountValue));
                invoice.SetPostedOtherCharges(Money.FromPounds(input.OtherCharges));
                if (invoice.GrandTotal < invoice.PaidAmount || invoice.GrandTotal < allocated)
                    throw new PostedEditRefusal(PostedEditRefusalCode.PaidExceedsTotal, "الإجمالي الجديد أقل من المدفوع على الفاتورة، مينفعش.");
                invoice.ApplyPaymentState(invoice.PaidAmount);
                invoice.MarkEdited(now);

                var rev = await revisions.GetCurrentRevisionNoAsync(DocumentKind.PurchaseInvoice, invoice.Id, ct) + 1;
                await revisions.AddAsync(new InvoiceRevision(DocumentKind.PurchaseInvoice, invoice.Id, rev, now,
                    TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), zone), zone.Id, reason.Trim(),
                    invoice.GrandTotal.Piastres, beforeJson, InvoiceRevisionDiffer.Serialize(await SnapshotAsync(invoice, ct)),
                    InvoiceRevisionDiffer.Serialize(stockEffect)), ct);
                await audit.AddAsync(new AuditLog(now, AuditAction, documentKind: DocumentKind.PurchaseInvoice, documentId: invoice.Id,
                    reason: $"revision {rev}: {reason.Trim()}"), ct);
                await uow.SaveChangesAsync(ct);
                newRev = rev; newTotal = invoice.GrandTotal;
            }, ct);
            return new PostedEditOutcome(true, newRev, newTotal, [], null);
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

    private static long DiscountRaw(DiscountKind kind, decimal value) => kind switch
    {
        DiscountKind.None => 0,
        DiscountKind.Percentage or DiscountKind.Amount => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero),
        _ => throw new DomainException($"Unknown discount kind: {kind}")
    };
}
