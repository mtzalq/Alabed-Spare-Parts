using Alabed.Application.Abstractions;
using Alabed.Domain.Common;

namespace Alabed.Application.Services;

/// <summary>
/// Party statement and balances, computed live from documents (GEN-03, LED-01/02):
/// balance = opening + invoices - returns - payments. Voided documents have no effect but
/// stay visible in document lists (PO-21). Debit-positive: positive balance = they owe us.
/// </summary>
public class PartyLedgerService(
    ICatalogRepository catalog,
    ISalesInvoiceRepository? salesInvoices,
    IPurchaseInvoiceRepository? purchaseInvoices,
    IPartyPaymentRepository payments,
    ISalesReturnRepository? salesReturns = null,
    IPurchaseReturnRepository? purchaseReturns = null)
{
    public async Task<Money> GetBalanceAsync(Guid partyId, CancellationToken ct = default)
    {
        var statement = await GetStatementAsync(partyId, ct: ct);
        return statement.FinalBalance;
    }

    public async Task<PartyStatement> GetStatementAsync(
        Guid partyId, DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        var entries = new List<(DateOnly Date, DateTime CreatedAt, LedgerEntry Entry)>();

        foreach (var ob in await catalog.GetOpeningBalancesAsync(partyId, ct))
        {
            var debit = ob.Side == BalanceSide.Debit ? ob.Amount : Money.Zero;
            var credit = ob.Side == BalanceSide.Credit ? ob.Amount : Money.Zero;
            entries.Add((ob.Date, ob.Date.ToDateTime(TimeOnly.MinValue),
                new LedgerEntry(ob.Date, "رصيد أول المدة", null, null, ob.Id, debit, credit, Money.Zero)));
        }

        if (salesInvoices is not null)
        foreach (var invoice in await salesInvoices.ListPostedAsync(partyId, ct))
        {
            entries.Add((invoice.Date, invoice.PostedAt ?? invoice.CreatedAt,
                new LedgerEntry(invoice.Date, "فاتورة بيع", invoice.Number, DocumentKind.SalesInvoice,
                    invoice.Id, invoice.Total, Money.Zero, Money.Zero)));
        }

        if (purchaseInvoices is not null)
        foreach (var invoice in await purchaseInvoices.ListPostedAsync(partyId, ct))
        {
            entries.Add((invoice.Date, invoice.PostedAt ?? invoice.CreatedAt,
                new LedgerEntry(invoice.Date, "فاتورة شراء", invoice.Number, DocumentKind.PurchaseInvoice,
                    invoice.Id, Money.Zero, invoice.GrandTotal, Money.Zero)));
        }

        if (salesReturns is not null)
        {
            foreach (var ret in await salesReturns.ListPostedAsync(partyId, ct))
            {
                entries.Add((ret.Date, ret.PostedAt ?? ret.CreatedAt,
                    new LedgerEntry(ret.Date, "مرتجع بيع", ret.Number, DocumentKind.SalesReturn,
                        ret.Id, Money.Zero, ret.Total, Money.Zero)));
            }
        }

        if (purchaseReturns is not null)
        {
            foreach (var ret in await purchaseReturns.ListPostedAsync(partyId, ct))
            {
                entries.Add((ret.Date, ret.PostedAt ?? ret.CreatedAt,
                    new LedgerEntry(ret.Date, "مرتجع شراء", ret.Number, DocumentKind.PurchaseReturn,
                        ret.Id, ret.Total, Money.Zero, Money.Zero)));
            }
        }

        foreach (var payment in await payments.ListPostedAsync(partyId, ct))
        {
            var isReceipt = payment.Direction == PaymentDirection.Receipt;
            entries.Add((payment.Date, payment.CreatedAt,
                new LedgerEntry(payment.Date, isReceipt ? "سند قبض" : "سند صرف", payment.Number,
                    DocumentKind.PaymentVoucher, payment.Id,
                    isReceipt ? Money.Zero : payment.Amount,
                    isReceipt ? payment.Amount : Money.Zero, Money.Zero)));
        }

        var running = Money.Zero;
        var result = new List<LedgerEntry>();

        foreach (var row in entries
            .OrderBy(e => e.Date)
            .ThenBy(e => e.CreatedAt))
        {
            if (to is not null && row.Date > to) continue;

            running = running + row.Entry.Debit - row.Entry.Credit;

            if (from is not null && row.Date < from) continue;

            result.Add(row.Entry with { RunningBalance = running });
        }

        // When a period filter is applied, "running" already walked ALL rows up to `to`,
        // so the final balance and the opening-of-period are both correct (PO-29 idea 10).
        return new PartyStatement(partyId, result, running);
    }

    /// <summary>
    /// BalanceNote for printing: the party's balance just before a posted document and
    /// right after it, from the same live ledger as the statement (GEN-03). The document
    /// must appear in the ledger (posted invoice/return/payment); otherwise throws.
    /// </summary>
    public async Task<DocumentBalanceNote> GetDocumentBalanceNoteAsync(
        Guid partyId, Guid documentId, CancellationToken ct = default)
    {
        var statement = await GetStatementAsync(partyId, ct: ct);
        var entry = statement.Entries.FirstOrDefault(e => e.DocumentId == documentId)
            ?? throw new DomainException("Document not found in the party ledger (posted documents only).");

        var after = entry.RunningBalance;
        var before = after - entry.Debit + entry.Credit;
        return new DocumentBalanceNote(before, after);
    }

    /// <summary>
    /// LED-02: balances of all parties; positive = debit (owes us), negative = credit.
    /// One list query per document kind, grouped in memory - no per-party round-trips.
    /// </summary>
    public async Task<IReadOnlyList<PartyBalanceRow>> GetAllBalancesAsync(CancellationToken ct = default)
    {
        var parties = await catalog.ListPartiesAsync(ct);
        var totals = parties.ToDictionary(p => p.Id, _ => Money.Zero);
        void Add(Guid partyId, Money delta)
        {
            if (totals.ContainsKey(partyId))
                totals[partyId] += delta;
        }

        foreach (var ob in await catalog.ListAllOpeningBalancesAsync(ct))
            Add(ob.PartyId, ob.Side == BalanceSide.Debit ? ob.Amount : -ob.Amount);

        if (salesInvoices is not null)
            foreach (var i in await salesInvoices.ListPostedAsync(null, ct))
                if (i.CustomerId is not null) Add(i.CustomerId.Value, i.Total);

        if (purchaseInvoices is not null)
            foreach (var i in await purchaseInvoices.ListPostedAsync(null, ct))
                if (i.SupplierId is not null) Add(i.SupplierId.Value, -i.GrandTotal);

        foreach (var p in await payments.ListPostedAsync(null, ct))
            Add(p.PartyId, p.Direction == PaymentDirection.Receipt ? -p.Amount : p.Amount);

        if (salesReturns is not null)
            foreach (var r in await salesReturns.ListPostedAsync(null, ct))
                Add(r.CustomerId, -r.Total);

        if (purchaseReturns is not null)
            foreach (var r in await purchaseReturns.ListPostedAsync(null, ct))
                Add(r.SupplierId, r.Total);

        return parties
            .Select(p => new PartyBalanceRow(p.Id, p.Code, p.Name, p.Type, totals[p.Id]))
            .ToList();
    }

}

/// <summary>Previous balance and balance right after a given posted document, for the invoice print footer (BalanceNote).</summary>
public sealed record DocumentBalanceNote(Money PreviousBalance, Money BalanceAfter);
