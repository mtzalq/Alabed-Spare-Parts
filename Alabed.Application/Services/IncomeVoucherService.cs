using Alabed.Application.Abstractions;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Documents;
using Alabed.Domain.Entities.Treasury;

namespace Alabed.Application.Services;

/// <summary>
/// TRE-04: miscellaneous (non-sales) income vouchers. Recorded vouchers add to the treasury
/// immediately and appear in its journal (T-TRE-04a); voiding follows PO-21 (reason, number
/// stays consumed). A refused voucher consumes no number (PO-04: validate before numbering).
/// </summary>
public class IncomeVoucherService(
    IIncomeVoucherRepository vouchers,
    IExpenseCategoryRepository categories,
    ICatalogRepository catalog,
    IDocumentSequenceRepository sequences,
    IUnitOfWork uow,
    ISystemClock clock,
    IAuditLogRepository? audit = null)
{
    public async Task<Guid> RecordAsync(
        DateOnly date, Guid categoryId, decimal amount, Guid paymentMethodId,
        string? notes = null, CancellationToken ct = default)
    {
        // Validate BEFORE numbering: a refused voucher consumes no number (PO-04).
        var guardedAmount = InputGuards.RequirePositivePounds(amount, "مبلغ الإيراد");
        InputGuards.GuardNotes(notes);
        _ = await categories.GetAsync(categoryId, ct)
            ?? throw new DomainException("بند الإيراد غير موجود.");
        _ = await catalog.GetPaymentMethodAsync(paymentMethodId, ct)
            ?? throw new DomainException("طريقة الدفع غير موجودة.");

        var voucher = new IncomeVoucher(
            date, categoryId, guardedAmount, paymentMethodId, notes, clock.UtcNow);

        var number = await sequences.NextNumberAsync(DocumentKind.IncomeVoucher, ct);
        voucher.SetNumber(number.ToString());

        await vouchers.AddAsync(voucher, ct);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "IncomeVoucher.Record", documentKind: DocumentKind.IncomeVoucher,
                documentId: voucher.Id), ct);
        await uow.SaveChangesAsync(ct);
        return voucher.Id;
    }

    public async Task VoidAsync(Guid voucherId, string reason, CancellationToken ct = default)
    {
        var voucher = await vouchers.GetAsync(voucherId, ct)
            ?? throw new DomainException("سند الإيراد غير موجود.");

        voucher.Void(reason, clock.UtcNow);
        if (audit is not null)
            await audit.AddAsync(new AuditLog(
                clock.UtcNow, "IncomeVoucher.Void", documentKind: DocumentKind.IncomeVoucher,
                documentId: voucher.Id, reason: reason), ct);
        await uow.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<IncomeVoucher>> ListAsync(
        DateOnly? from = null, DateOnly? to = null, Guid? categoryId = null,
        bool includeVoided = false, CancellationToken ct = default) =>
        vouchers.ListAsync(from, to, categoryId, includeVoided, ct);
}
