using Alabed.Application.Abstractions;
using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>One treasury journal line: money in or out with the running balance after it.</summary>
public sealed record TreasuryJournalEntry(
    DateOnly Date,
    string? Number,
    string Description,
    Money AmountIn,
    Money AmountOut,
    Money RunningBalance);

/// <summary>
/// Treasury/bank journal (T-EXP-02a "يظهر في يوميتها"): posted receipt vouchers add to the
/// method's balance, disbursement vouchers and posted expense vouchers subtract from it.
/// Voided documents are out of the journal; their numbers stay consumed (PO-04/PO-21).
/// </summary>
public class TreasuryJournalService(IPartyPaymentRepository payments, IExpenseRepository expenses, IIncomeVoucherRepository? incomes = null, ITreasuryTransferRepository? transfers = null)
{
    public async Task<IReadOnlyList<TreasuryJournalEntry>> GetJournalAsync(
        Guid paymentMethodId, DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        var rows = new List<(DateOnly Date, DateTime At, string? Number, string Description, Money In, Money Out)>();

        foreach (var p in (await payments.ListPostedAsync(null, ct)).Where(p => p.PaymentMethodId == paymentMethodId))
        {
            var isReceipt = p.Direction == PaymentDirection.Receipt;
            rows.Add((p.Date, p.CreatedAt, p.Number,
                isReceipt ? "سند قبض" : "سند صرف",
                isReceipt ? p.Amount : Money.Zero,
                isReceipt ? Money.Zero : p.Amount));
        }

        foreach (var e in (await expenses.ListAsync(from, to, ct: ct)).Where(e => e.PaymentMethodId == paymentMethodId))
            rows.Add((e.Date, e.CreatedAt, e.Number, "سند مصروف", Money.Zero, e.Amount));

        if (incomes is not null)
            foreach (var v in (await incomes.ListAsync(from, to, ct: ct)).Where(v => v.PaymentMethodId == paymentMethodId))
                rows.Add((v.Date, v.CreatedAt, v.Number, "سند إيراد", v.Amount, Money.Zero));

        if (transfers is not null)
            foreach (var t in await transfers.ListAsync(from, to, ct))
            {
                if (t.FromMethodId == paymentMethodId)
                    rows.Add((t.Date, t.CreatedAt, t.Number, "تحويل صادر", Money.Zero, t.Amount));
                if (t.ToMethodId == paymentMethodId)
                    rows.Add((t.Date, t.CreatedAt, t.Number, "تحويل وارد", t.Amount, Money.Zero));
            }

        if (from is not null) rows = rows.Where(r => r.Date >= from.Value).ToList();
        if (to is not null) rows = rows.Where(r => r.Date <= to.Value).ToList();

        var journal = new List<TreasuryJournalEntry>();
        var running = Money.Zero;
        foreach (var r in rows.OrderBy(r => r.Date).ThenBy(r => r.At))
        {
            running = running + r.In - r.Out;
            journal.Add(new TreasuryJournalEntry(r.Date, r.Number, r.Description, r.In, r.Out, running));
        }
        return journal;
    }

    /// <summary>Current balance of one payment method: receipts in minus disbursements and expenses out.</summary>
    public async Task<Money> GetBalanceAsync(Guid paymentMethodId, CancellationToken ct = default)
    {
        var journal = await GetJournalAsync(paymentMethodId, ct: ct);
        return journal.Count == 0 ? Money.Zero : journal[^1].RunningBalance;
    }
}
