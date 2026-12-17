using Alabed.Domain.Common;

namespace Alabed.Application;

/// <summary>Non-blocking warnings returned by posting (GEN-08). The only blocking rule is negative stock (D-12, P-02).</summary>
public enum PostingWarning
{
    SaleBelowCost,
    CreditLimitExceeded,
    CostUnknown,
    NegativeStockAllowed
}

public sealed record PostResult(string Number, IReadOnlyList<PostingWarning> Warnings);

public sealed record InvoiceLineInput(
    Guid ProductId,
    Guid ProductUnitId,
    decimal Quantity,
    decimal UnitPrice,
    DiscountKind DiscountKind = DiscountKind.None,
    decimal DiscountValue = 0m,
    string? Description = null,
    Guid? BatchId = null,
    string? BatchNo = null,
    DateOnly? ExpiryDate = null);

public sealed record CreateSalesInvoiceInput(
    DateOnly Date,
    Guid? CustomerId,
    Guid? PriceListId,
    Guid? WarehouseId,
    DateOnly? DueDate,
    string? Notes,
    IReadOnlyList<InvoiceLineInput> Lines,
    DiscountKind InvoiceDiscountKind = DiscountKind.None,
    decimal InvoiceDiscountValue = 0m,
    /// <summary>Wall-clock time of day as picked; null = now. Stored as-is (schema v12).</summary>
    TimeOnly? Time = null);

public sealed record CreatePurchaseInvoiceInput(
    DateOnly Date,
    Guid SupplierId,
    string? SupplierInvoiceNumber,
    Guid? WarehouseId,
    DateOnly? DueDate,
    string? Notes,
    IReadOnlyList<InvoiceLineInput> Lines,
    decimal OtherCharges = 0m,
    DiscountKind InvoiceDiscountKind = DiscountKind.None,
    decimal InvoiceDiscountValue = 0m,
    /// <summary>Wall-clock time of day as picked; null = now. Stored as-is (schema v12).</summary>
    TimeOnly? Time = null);

public sealed record PostSalesOptions(
    bool FullCashPayment = false,
    Guid? PaymentMethodId = null,
    decimal? ReceivedAmount = null,
    /// <summary>SAL-09b: allow ReceivedAmount below the total, leaving the rest as credit on the customer. Refused unless explicitly switched on.</summary>
    bool AllowCreditRemainder = false);

public sealed record AllocationInput(DocumentKind InvoiceKind, Guid InvoiceId, decimal Amount);

public sealed record LedgerEntry(
    DateOnly Date,
    string Description,
    string? DocumentNumber,
    DocumentKind? DocumentKindValue,
    Guid? DocumentId,
    Money Debit,
    Money Credit,
    Money RunningBalance);

public sealed record PartyStatement(
    Guid PartyId,
    IReadOnlyList<LedgerEntry> Entries,
    Money FinalBalance);

public sealed record PartyBalanceRow(
    Guid PartyId,
    string Code,
    string Name,
    PartyType Type,
    Money Balance);

/// <summary>PO-25 price suggestion result: the price and which step of the chain produced it.</summary>
public sealed record PriceSuggestion(Money Price, string Source);

/// <summary>
/// A2 drafts lifecycle: one row of the drafts list (sales or purchase). Total is the
/// invoice total after header discount, already maintained on the draft.
/// </summary>
public sealed record DraftInvoiceSummary(
    Guid Id,
    DateOnly Date,
    DateTime CreatedAt,
    Guid? PartyId,
    string? PartyName,
    int LineCount,
    Money Total,
    /// <summary>Wall-clock time of day as picked (stored as-is); null on pre-v12 rows.</summary>
    TimeOnly? Time = null);

/// <summary>
/// D-UX-15/DEF-141: one row of the return-source invoice picker - a posted invoice that
/// still has something left to return (fully returned invoices are filtered out).
/// </summary>
public sealed record ReturnableInvoiceRow(
    Guid InvoiceId,
    string Number,
    DateOnly Date,
    Guid? PartyId,
    string? PartyName,
    Money Total,
    Money PaidAmount,
    int LineCount);

/// <summary>Invoice history list row (F-screens): any status, filtered, without lines.</summary>
public sealed record InvoiceHistoryRow(
    Guid InvoiceId,
    string? Number,
    DateOnly Date,
    Guid? PartyId,
    string? PartyName,
    Money Total,
    Money PaidAmount,
    DocumentStatus Status,
    /// <summary>Wall-clock time of day as picked (stored as-is); null on pre-v12 rows.</summary>
    TimeOnly? Time = null);

/// <summary>F4/F5 receipt/payment voucher list row (posted vouchers).</summary>
public sealed record VoucherRow(
    Guid Id,
    string? Number,
    DateOnly Date,
    Guid PartyId,
    string? PartyName,
    PaymentDirection Direction,
    Money Amount,
    Money AllocatedAmount,
    Money UnallocatedAmount,
    Guid PaymentMethodId,
    string? PaymentMethodName,
    /// <summary>Number of the invoice the voucher is allocated to (e.g. the SAL-04 shortcut voucher shows "من فاتورة X"). Null when unallocated.</summary>
    string? SourceDocumentNumber,
    /// <summary>Wall-clock time of day as picked (stored as-is); null on pre-v12 rows.</summary>
    TimeOnly? Time = null);

/// <summary>
/// One line of a picked invoice with its remaining returnable quantity (the RET-06 cap source).
/// Lines with nothing left to return are omitted. RemainingBase is in the base unit;
/// RemainingInSoldUnit converts it back to the unit the line was sold in. UnitPrice is the sold price for sales invoices and the unit cost for purchase invoices.
/// </summary>
public sealed record ReturnableLineRow(
    Guid LineId,
    Guid ProductId,
    Guid ProductUnitId,
    string ProductName,
    Quantity SoldQuantity,
    Quantity AlreadyReturnedBase,
    Quantity RemainingBase,
    Quantity RemainingInSoldUnit,
    Money UnitPrice,
    DiscountKind DiscountKind,
    long DiscountValue,
    Money LineTotal);

/// <summary>Return total exactly as posting computes it: Total is net of the header-discount share; ItemShares are per line in line order.</summary>
public sealed record ReturnTotalPreview(Alabed.Domain.Common.Money Total, Alabed.Domain.Common.Money HeaderDiscountShare, IReadOnlyList<Alabed.Domain.Common.Money> ItemShares);

public sealed record CreateSalesReturnInput(
    DateOnly Date,
    Guid CustomerId,
    Guid? WarehouseId,
    Guid? SalesInvoiceId,
    string? Notes,
    IReadOnlyList<SalesReturnLineInput> Lines);

/// <summary>RET-02: linked lines name the original invoice line (price/discount come from it); unlinked lines carry a manual price.</summary>
public sealed record SalesReturnLineInput(
    Guid? SourceInvoiceLineId,
    Guid ProductId,
    Guid ProductUnitId,
    decimal Quantity,
    decimal? UnitPrice,
    Guid? BatchId = null);

public sealed record PostReturnOptions(
    Alabed.Domain.Entities.Returns.RefundMethod RefundMethod,
    string Reason,
    Guid? PaymentMethodId = null);

public sealed record CreatePurchaseReturnInput(
    DateOnly Date,
    Guid SupplierId,
    Guid? WarehouseId,
    Guid? PurchaseInvoiceId,
    string? Notes,
    IReadOnlyList<SalesReturnLineInput> Lines);

/// <summary>Search-box suggestion for a party (supplier or customer).</summary>
public sealed record PartySuggestion(Guid Id, string Code, string Name, string? Phone);

/// <summary>On-hand balance of one product in one warehouse, in base units.</summary>
public sealed record ProductBalance(Guid ProductId, decimal OnHand);

/// <summary>Result of the early "can I sell this quantity" check (Ok false = refuse with Message).</summary>
public sealed record SellCheck(bool Ok, decimal OnHand, string? Message);

/// <summary>One previous posted invoice of a customer, for the sales-screen brief.</summary>
public sealed record CustomerInvoiceBrief(
    Guid InvoiceId, string? Number, DateOnly Date, TimeOnly? Time, int ItemCount, Money Total);

// ---- Posted-invoice edit (PO-51) ----

/// <summary>One line of a posted-invoice edit. LineId = the existing line it keeps (null = new line).</summary>
public sealed record EditPostedLineInput(
    Guid? LineId,
    Guid ProductId,
    Guid ProductUnitId,
    decimal Quantity,
    decimal UnitPrice,
    DiscountKind DiscountKind = DiscountKind.None,
    decimal DiscountValue = 0m,
    string? Description = null,
    Guid? BatchId = null);

/// <summary>The whole new state of a posted sales invoice. Lines missing from the list are removed.</summary>
public sealed record EditPostedSalesInput(
    DateOnly Date,
    TimeOnly? Time,
    Guid? CustomerId,
    Guid? PriceListId,
    DateOnly? DueDate,
    string? Notes,
    IReadOnlyList<EditPostedLineInput> Lines,
    DiscountKind InvoiceDiscountKind = DiscountKind.None,
    decimal InvoiceDiscountValue = 0m);

/// <summary>Posted invoice opened for editing plus the stale token to hand back on save.</summary>
public sealed record PostedSalesForEdit(Alabed.Domain.Entities.Invoices.SalesInvoice Invoice, DateTime Token);

/// <summary>Posted invoice opened for the revision-aware edit: entity (draft-detail shape), current revision number (0 = never edited), legacy token, and whether editing is allowed now.</summary>
public sealed record PostedSalesInvoiceForEdit(Alabed.Domain.Entities.Invoices.SalesInvoice Invoice, int CurrentRevision, DateTime LegacyToken,
    Alabed.Application.Services.EditEligibility Eligibility);

public sealed record PostedEditResult(IReadOnlyList<PostingWarning> Warnings);

/// <summary>Last edit of a posted invoice, from the audit log ("معدّلة" mark on prints and lists).</summary>
public sealed record InvoiceEditMark(DateTime LastEditedAtUtc);

/// <summary>Supplier's posted purchase invoice, newest first. Total includes OtherCharges.</summary>
public sealed record SupplierInvoiceBrief(Guid InvoiceId, string? Number, DateOnly Date, TimeOnly? Time,
    int ItemCount, Money Total);

/// <summary>One line of a posted PURCHASE edit. LineId = the existing line it keeps (null = new line).</summary>
public sealed record EditPostedPurchaseLineInput(
    Guid? LineId, Guid ProductId, Guid ProductUnitId, decimal Quantity, decimal UnitPrice,
    DiscountKind DiscountKind = DiscountKind.None, decimal DiscountValue = 0m,
    string? Description = null, string? BatchNo = null, DateOnly? ExpiryDate = null);

/// <summary>The whole new state of a posted purchase invoice. Existing lines must all be present.</summary>
public sealed record EditPostedPurchaseInput(
    DateOnly Date, TimeOnly? Time, Guid SupplierId, string? SupplierInvoiceNumber, DateOnly? DueDate, string? Notes,
    IReadOnlyList<EditPostedPurchaseLineInput> Lines,
    decimal OtherCharges = 0m, DiscountKind InvoiceDiscountKind = DiscountKind.None, decimal InvoiceDiscountValue = 0m);

public sealed record PostedPurchaseInvoiceForEdit(Alabed.Domain.Entities.Invoices.PurchaseInvoice Invoice, int CurrentRevision,
    Alabed.Application.Services.EditEligibility Eligibility);

/// <summary>
/// Stage 9 (D17): everything a printed voucher needs, in one place. There was no voucher print path at all,
/// so the customer never got a receipt for a payment. The screen and the printer both read this.
/// </summary>
public sealed record VoucherPrintModel(
    string? Number,
    string Title,                 // "سند قبض" / "سند صرف"
    DateOnly Date,
    string DateText,
    string TimeText,
    string PartyName,
    string AmountText,
    Money Amount,
    string MethodName,
    string? Notes,
    bool IsVoided,
    string? VoidReason,
    IReadOnlyList<VoucherPrintAllocation> AllocatedTo,
    Money UnallocatedAmount);

/// <summary>One invoice the voucher was distributed over, as the printed sheet shows it: number (null when the
/// document is unnumbered), the invoice's own date, and the part of the voucher that settled it.</summary>
public sealed record VoucherPrintAllocation(string? DocumentNumber, string DateText, DocumentKind Kind, Money Amount);

/// <summary>10.3: the batch a sale line defaults to (FEFO) and what it still has in the warehouse.</summary>
public sealed record BatchPick(Guid BatchId, string BatchNo, DateOnly? ExpiryDate, Alabed.Domain.Common.Quantity Available);
