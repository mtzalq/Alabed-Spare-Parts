using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Payments;

namespace Alabed.Application.Services;

/// <summary>
/// Receipt/disbursement vouchers with allocation across invoices (PAY-01/02). The payment
/// engine is the only writer of invoice PaidAmount/PaymentStatus (PO-20). The unallocated
/// remainder stays as a balance on the party's account (T-PAY-02b).
/// </summary>
public class PaymentService(
    IPartyPaymentRepository payments,
    ISalesInvoiceRepository salesInvoices,
    IPurchaseInvoiceRepository purchaseInvoices,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null,
    ISalesReturnRepository? salesReturns = null,
    IPurchaseReturnRepository? purchaseReturns = null,
    ICatalogRepository? catalog = null,
    BusinessDateService? businessDate = null,
    IChequeRepository? cheques = null)
{
    public async Task<Guid> CreateAsync(
        DateOnly date,
        Guid partyId,
        PaymentDirection direction,
        decimal amount,
        Guid paymentMethodId,
        IReadOnlyList<AllocationInput> allocations,
        string? notes = null,
        CancellationToken ct = default,
        /// <summary>Wall-clock time of day as picked; null = now. Stored as-is (schema v12). Placed after ct so existing positional callers keep compiling.</summary>
        TimeOnly? time = null,
        /// <summary>Stage 6 (D3): spread the unallocated part over the party's open invoices, oldest first.
        /// Pass false when the caller deliberately leaves the voucher as the party's unallocated credit.</summary>
        bool autoAllocate = true)
    {
        var guardedAmount = InputGuards.RequirePositivePounds(amount, "مبلغ السند");
        var paymentAmount = guardedAmount;

        // Validate every allocation BEFORE numbering: a refused voucher consumes no number (PO-04).
        var payment = new PartyPayment(
            date, partyId, direction, paymentAmount, paymentMethodId,
            notes: notes, createdAt: clock.UtcNow,
            timeUtc: DocumentTime.ToUtc(date, time, clock.UtcNow, await (businessDate ?? new BusinessDateService(clock)).ZoneAsync(ct)));

        foreach (var allocation in allocations)
        {
            var allocationAmount = Money.FromPounds(allocation.Amount);
            await ApplyAllocationAsync(payment, allocation.InvoiceKind, allocation.InvoiceId, allocationAmount, ct);
        }

        // Stage 6 (D3): a voucher written without allocations is spread over the party's open invoices,
        // oldest first, so the aging report and the statement read the same number.
        if (autoAllocate && allocations.Count == 0)
            await AutoAllocateAsync(payment, ct);

        var number = await sequences.NextNumberAsync(DocumentKind.PaymentVoucher, ct);
        payment.AssignNumber(number.ToString());

        await payments.AddAsync(payment, ct);
        await uow.SaveChangesAsync(ct);
        return payment.Id;
    }

    /// <summary>
    /// Stage 6 (D3): spreads the unallocated part of a voucher over the party's posted invoices with
    /// money still due on them, oldest first. Never allocates more than an invoice's remaining amount,
    /// and leaves any leftover as the party's unallocated credit (PAY-05 keeps working on it).
    /// </summary>
    private async Task AutoAllocateAsync(PartyPayment payment, CancellationToken ct)
    {
        var left = payment.UnallocatedAmount;
        if (left <= Money.Zero) return;

        // The list only decides the order; the remaining amount is read from the invoice itself, so a
        // stale PaidAmount in a list projection can never make an allocation overshoot.
        if (payment.Direction == PaymentDirection.Receipt)
        {
            var order = (await salesInvoices.ListPostedAsync(ct: ct))
                .Where(i => i.CustomerId == payment.PartyId)
                .OrderBy(i => i.Date).ThenBy(i => i.Number, StringComparer.Ordinal)
                .Select(i => i.Id).ToList();
            foreach (var id in order)
            {
                if (left <= Money.Zero) break;
                var invoice = await salesInvoices.GetWithLinesAsync(id, ct);
                if (invoice is null || invoice.Status != DocumentStatus.Posted) continue;
                var remaining = invoice.Total - invoice.PaidAmount;
                if (remaining <= Money.Zero) continue;
                var slice = left <= remaining ? left : remaining;
                await ApplyAllocationAsync(payment, DocumentKind.SalesInvoice, id, slice, ct);
                left -= slice;
            }
        }
        else if (payment.Direction == PaymentDirection.Disbursement)
        {
            var order = (await purchaseInvoices.ListPostedAsync(ct: ct))
                .Where(i => i.SupplierId == payment.PartyId)
                .OrderBy(i => i.Date).ThenBy(i => i.Number, StringComparer.Ordinal)
                .Select(i => i.Id).ToList();
            foreach (var id in order)
            {
                if (left <= Money.Zero) break;
                var invoice = await purchaseInvoices.GetWithLinesAsync(id, ct);
                if (invoice is null || invoice.Status != DocumentStatus.Posted) continue;
                var remaining = invoice.GrandTotal - invoice.PaidAmount;
                if (remaining <= Money.Zero) continue;
                var slice = left <= remaining ? left : remaining;
                await ApplyAllocationAsync(payment, DocumentKind.PurchaseInvoice, id, slice, ct);
                left -= slice;
            }
        }
    }

    private async Task ApplyAllocationAsync(
        PartyPayment payment, DocumentKind kind, Guid invoiceId, Money amount, CancellationToken ct)
    {
        Money remaining;
        Money newPaid;

        if (kind == DocumentKind.SalesInvoice)
        {
            var invoice = await salesInvoices.GetWithLinesAsync(invoiceId, ct)
                ?? throw new DomainException("Sales invoice not found.");

            if (invoice.Status != DocumentStatus.Posted)
                throw new DomainException("Allocations target posted, non-voided invoices only.");

            if (payment.Direction != PaymentDirection.Receipt)
                throw new DomainException("سند الصرف لا يوزع على فاتورة بيع: قبض من العميل فقط.");

            if (invoice.CustomerId != payment.PartyId)
                throw new DomainException("لا يمكن توزيع السند على فاتورة عميل آخر.");

            remaining = invoice.Total - invoice.PaidAmount;
            if (amount > remaining)
                throw new DomainException($"Allocation exceeds the invoice remaining amount ({remaining}).");

            newPaid = invoice.PaidAmount + amount;
            payment.AddAllocation(Guid.NewGuid(), kind, invoiceId, amount);
            invoice.ApplyPaymentState(newPaid); // PO-20: payment engine only
        }
        else if (kind == DocumentKind.PurchaseInvoice)
        {
            var invoice = await purchaseInvoices.GetWithLinesAsync(invoiceId, ct)
                ?? throw new DomainException("Purchase invoice not found.");

            if (invoice.Status != DocumentStatus.Posted)
                throw new DomainException("Allocations target posted, non-voided invoices only.");

            if (payment.Direction != PaymentDirection.Disbursement)
                throw new DomainException("سند القبض لا يوزع على فاتورة شراء: صرف للمورد فقط.");

            if (invoice.SupplierId != payment.PartyId)
                throw new DomainException("لا يمكن توزيع السند على فاتورة مورد آخر.");

            remaining = invoice.GrandTotal - invoice.PaidAmount;
            if (amount > remaining)
                throw new DomainException($"Allocation exceeds the invoice remaining amount ({remaining}).");

            newPaid = invoice.PaidAmount + amount;
            payment.AddAllocation(Guid.NewGuid(), kind, invoiceId, amount);
            invoice.ApplyPaymentState(newPaid);
        }
        else
        {
            throw new DomainException("Allocations target sales or purchase invoices.");
        }
    }

    /// <summary>
    /// Stage 9 (D17): the printed voucher. Reads the stored voucher and its allocations; the printer adds the
    /// shop header and the amount in words (Alabed.Printing.Tafqeet) exactly as it does for invoices.
    /// </summary>
    public async Task<VoucherPrintModel?> GetPrintModelAsync(Guid paymentId, CancellationToken ct = default)
    {
        var payment = await payments.GetWithAllocationsAsync(paymentId, ct);
        if (payment is null) return null;

        var partyName = "";
        if (catalog is not null && await catalog.GetPartyAsync(payment.PartyId, ct) is { } party)
            partyName = party.Name;
        var methodName = "";
        if (catalog is not null && await catalog.GetPaymentMethodAsync(payment.PaymentMethodId, ct) is { } method)
            methodName = method.Name;

        var allocated = new List<VoucherPrintAllocation>();
        foreach (var allocation in payment.Allocations)
        {
            string? number = null;
            string dateText = "";
            if (allocation.InvoiceKind == DocumentKind.SalesInvoice)
            {
                var invoice = await salesInvoices.GetWithLinesAsync(allocation.InvoiceId, ct);
                number = invoice?.Number;
                dateText = invoice?.Date.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            }
            else if (allocation.InvoiceKind == DocumentKind.PurchaseInvoice)
            {
                var invoice = await purchaseInvoices.GetWithLinesAsync(allocation.InvoiceId, ct);
                number = invoice?.Number;
                dateText = invoice?.Date.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            }
            allocated.Add(new VoucherPrintAllocation(number, dateText, allocation.InvoiceKind, allocation.Amount));
        }

        return new VoucherPrintModel(
            payment.Number,
            payment.Direction == PaymentDirection.Receipt ? "سند قبض" : "سند صرف",
            payment.Date,
            payment.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            payment.TimeUtc is { } t ? t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "",
            partyName,
            payment.Amount.ToPounds().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            payment.Amount,
            methodName,
            payment.Notes,
            payment.Status == DocumentStatus.Voided,
            payment.VoidReason,
            allocated,
            payment.UnallocatedAmount);
    }

    /// <summary>PAY-05: the party's unallocated credit available for offset (the suggestion in T-PAY-05a).</summary>
    /// <summary>
    /// F4/F5 voucher lists: posted receipt/payment vouchers, filtered, newest first.
    /// Party/method names are resolved when a catalog repository is wired; otherwise null.
    /// </summary>
    public async Task<IReadOnlyList<VoucherRow>> ListVouchersAsync(
        Guid? partyId = null, Alabed.Domain.Common.PaymentDirection? direction = null,
        DateOnly? from = null, DateOnly? to = null,
        string? numberContains = null, int take = 200, CancellationToken ct = default)
    {
        var list = await payments.SearchPostedAsync(partyId, direction, from, to,
            string.IsNullOrWhiteSpace(numberContains) ? null : numberContains.Trim(), take, ct);

        Dictionary<Guid, string>? partyNames = null, methodNames = null;
        if (catalog is not null)
        {
            partyNames = (await catalog.ListPartiesAsync(ct)).ToDictionary(p => p.Id, p => p.Name);
            methodNames = (await catalog.ListPaymentMethodsAsync(ct)).ToDictionary(m => m.Id, m => m.Name);
        }

        // Source document numbers for allocated vouchers (the SAL-04 shortcut voucher is
        // deliberately unnumbered; the list shows its invoice number instead).
        var salesIds = list.SelectMany(p => p.Allocations)
            .Where(a => a.InvoiceKind == DocumentKind.SalesInvoice).Select(a => a.InvoiceId).Distinct().ToList();
        var purchaseIds = list.SelectMany(p => p.Allocations)
            .Where(a => a.InvoiceKind == DocumentKind.PurchaseInvoice).Select(a => a.InvoiceId).Distinct().ToList();
        var numbers = new Dictionary<Guid, string?>();
        foreach (var id in salesIds)
            numbers[id] = (await salesInvoices.GetWithLinesAsync(id, ct))?.Number;
        foreach (var id in purchaseIds)
            numbers[id] = (await purchaseInvoices.GetWithLinesAsync(id, ct))?.Number;

        return list.Select(p => new VoucherRow(
            p.Id, p.Number, p.Date, p.PartyId,
            partyNames is not null && partyNames.TryGetValue(p.PartyId, out var pn) ? pn : null,
            p.Direction, p.Amount, p.AllocatedAmount, p.UnallocatedAmount, p.PaymentMethodId,
            methodNames is not null && methodNames.TryGetValue(p.PaymentMethodId, out var mn) ? mn : null,
            p.Allocations.Select(a => numbers.TryGetValue(a.InvoiceId, out var n) ? n : null)
                .FirstOrDefault(n => !string.IsNullOrEmpty(n)),
            DocumentTime.ToLocal(p.Date, p.TimeUtc)))
            .ToList();
    }

    public async Task<Money> GetUnallocatedCreditAsync(
        Guid partyId, PaymentDirection direction, CancellationToken ct = default)
    {
        var posted = await payments.ListPostedAsync(partyId, ct);
        return posted.Where(p => p.Direction == direction)
            .Aggregate(Money.Zero, (sum, p) => sum + p.UnallocatedAmount);
    }

    /// <summary>
    /// PAY-05: offsets an outstanding invoice from the party's unallocated credit, oldest
    /// payment first, until the invoice is covered or the credit runs out. No cash moves;
    /// the allocations only consume existing remainders. Returns the applied amount.
    /// </summary>
    public async Task<Money> ApplyCreditAsync(
        Guid partyId, DocumentKind invoiceKind, Guid invoiceId, CancellationToken ct = default)
    {
        var direction = invoiceKind switch
        {
            DocumentKind.SalesInvoice => PaymentDirection.Receipt,
            DocumentKind.PurchaseInvoice => PaymentDirection.Disbursement,
            _ => throw new DomainException("Allocations target sales or purchase invoices."),
        };

        Money outstanding = invoiceKind == DocumentKind.SalesInvoice
            ? (await salesInvoices.GetWithLinesAsync(invoiceId, ct)) is { } s && s.CustomerId == partyId
                ? s.Total - s.PaidAmount
                : throw new DomainException("الفاتورة غير موجودة أو لعميل آخر.")
            : (await purchaseInvoices.GetWithLinesAsync(invoiceId, ct)) is { } p2 && p2.SupplierId == partyId
                ? p2.GrandTotal - p2.PaidAmount
                : throw new DomainException("الفاتورة غير موجودة أو لمورد آخر.");

        var posted = await payments.ListPostedAsync(partyId, ct);
        var sourceIds = posted
            .Where(p => p.Direction == direction && p.UnallocatedAmount > Money.Zero)
            .OrderBy(p => p.Date).ThenBy(p => p.CreatedAt)
            .Select(p => p.Id)
            .ToList();

        var applied = Money.Zero;
        foreach (var sourceId in sourceIds)
        {
            if (outstanding <= Money.Zero)
                break;
            var tracked = await payments.GetWithAllocationsAsync(sourceId, ct);
            if (tracked is null || tracked.UnallocatedAmount <= Money.Zero)
                continue;
            var amount = tracked.UnallocatedAmount <= outstanding ? tracked.UnallocatedAmount : outstanding;
            await ApplyAllocationAsync(tracked, invoiceKind, invoiceId, amount, ct);
            outstanding -= amount;
            applied += amount;
        }

        if (applied > Money.Zero)
            await uow.SaveChangesAsync(ct);
        return applied;
    }

    /// <summary>Void a payment (PO-21 for vouchers): frees its allocations from the invoices.</summary>
    public async Task VoidAsync(Guid paymentId, string reason, CancellationToken ct = default,
        /// <summary>Stage 9 (D2): set by ChequeService.BounceAsync, the one road allowed to void a cheque's
        /// collection voucher - it bounces the cheque in the same commit.</summary>
        bool fromChequeBounce = false)
    {
        var payment = await payments.GetWithAllocationsAsync(paymentId, ct)
            ?? throw new DomainException("Payment not found.");

        // Void-chain guard (v24 review): a return's cash-refund voucher is voided only together
        // with its return (DEF-93); voiding it alone would leave a posted return whose refund
        // money leg silently disappeared.
        if (salesReturns is not null
            && (await salesReturns.ListPostedAsync(ct: ct)).Any(r => r.RefundPaymentId == paymentId))
            throw new DomainException("السند ده رد نقدي لمرتجع بيع مرحل. الغي المرتجع وهو هيلغي السند معاه.");
        if (purchaseReturns is not null
            && (await purchaseReturns.ListPostedAsync(ct: ct)).Any(r => r.RefundPaymentId == paymentId))
            throw new DomainException("السند ده رد نقدي لمرتجع شراء مرحل. الغي المرتجع وهو هيلغي السند معاه.");

        // Stage 9 (D2): a cheque collection's voucher is the cheque's money leg. Voiding it alone leaves the
        // cheque marked "collected" with no voucher behind it, so the amount counts twice. Bounce the cheque
        // (which voids this voucher with it) instead of voiding the voucher on its own.
        if (cheques is not null && !fromChequeBounce)
        {
            var collected = (await cheques.ListAsync(status: ChequeStatus.Collected, ct: ct))
                .FirstOrDefault(c => c.CollectionPaymentId == paymentId);
            if (collected is not null)
                throw new DomainException(
                    $"السند ده تحصيل شيك رقم {collected.ChequeNumber}. أرجّع الشيك (مرتجع) وهو هيلغي السند معاه، مش تلغي السند لوحده.");
        }

        foreach (var allocation in payment.Allocations.ToList())
        {
            if (allocation.InvoiceKind == DocumentKind.SalesInvoice)
            {
                var invoice = await salesInvoices.GetWithLinesAsync(allocation.InvoiceId, ct);
                invoice?.ApplyPaymentState(invoice.PaidAmount - allocation.Amount);
            }
            else if (allocation.InvoiceKind == DocumentKind.PurchaseInvoice)
            {
                var invoice = await purchaseInvoices.GetWithLinesAsync(allocation.InvoiceId, ct);
                invoice?.ApplyPaymentState(invoice.PaidAmount - allocation.Amount);
            }
        }

        payment.Void(reason, clock.UtcNow);

        if (audit is not null)
            await audit.AddAsync(new Alabed.Domain.Entities.Documents.AuditLog(
                clock.UtcNow, "Payment.Void", documentKind: DocumentKind.PaymentVoucher,
                documentId: payment.Id, reason: reason), ct);

        await uow.SaveChangesAsync(ct);
    }
}
