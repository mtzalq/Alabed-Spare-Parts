namespace Alabed.Domain.Common;

public enum PartyType
{
    Customer = 1,
    Supplier = 2,
    Both = 3
}

/// <summary>Document lifecycle (GEN-02). No delete for posted documents; void with written reason.</summary>
public enum DocumentStatus
{
    Draft = 1,
    Posted = 2,
    Voided = 3
}

public enum PaymentStatus
{
    Unpaid = 1,
    PartiallyPaid = 2,
    Paid = 3
}

/// <summary>Discount kind; Value is hundredths of a percent (10.00% = 1000) or piastres for Amount.</summary>
public enum DiscountKind
{
    None = 0,
    Percentage = 1,
    Amount = 2
}

public enum StockMovementType
{
    /// <summary>+qty at actual purchase cost; enters the cost basis.</summary>
    PurchaseReceipt = 1,
    /// <summary>-qty at the original purchase cost; reduces the cost basis (void of a purchase, PO-21).</summary>
    PurchaseReversal = 2,
    /// <summary>-qty at the current average cost snapshot; does not change the cost basis.</summary>
    SaleIssue = 3,
    /// <summary>+qty at the cost the goods left at; re-enters the cost basis.</summary>
    SaleReturnReceipt = 4,
    /// <summary>-qty at current average cost; does not change the cost basis.</summary>
    PurchaseReturnIssue = 5,
    /// <summary>+qty at a declared cost, or without cost (PO-10: flagged "cost unknown").</summary>
    OpeningBalance = 6,
    /// <summary>+/- qty from a stocktaking session; positive adjustments enter the cost basis.</summary>
    StockAdjustment = 7,
    /// <summary>-qty out of the source warehouse on a transfer; valued at the running average.</summary>
    TransferOut = 8,
    /// <summary>+qty into the destination warehouse on a transfer; enters that warehouse's cost basis.</summary>
    TransferIn = 9,
    /// <summary>+qty that lifts an old negative balance to zero (owner button), unit cost 0; never produced by normal flows.</summary>
    NegativeBalanceCorrection = 10
}

public enum PaymentDirection
{
    /// <summary>قبض: money in from a customer.</summary>
    Receipt = 1,
    /// <summary>صرف: money out to a supplier.</summary>
    Disbursement = 2
}

/// <summary>Costing method setting (PO-03): weighted average default, last purchase price optional.</summary>
public enum CostingMethod
{
    WeightedAverage = 1,
    LastPurchasePrice = 2
}

/// <summary>Opening-balance side: Debit = the party owes us; Credit = we owe the party.</summary>
public enum BalanceSide
{
    Debit = 1,
    Credit = 2
}

/// <summary>Document kinds used for numbering sequences and movement sources.</summary>
public enum ChequeDirection
{
    /// <summary>وارد: from a customer.</summary>
    Incoming = 1,
    /// <summary>صادر: to a supplier.</summary>
    Outgoing = 2
}

public enum ChequeStatus
{
    /// <summary>تحت التحصيل: no ledger or treasury effect yet (PO-05).</summary>
    Pending = 1,
    /// <summary>محصل: collected into a bank/treasury method through a voucher (BNK-04).</summary>
    Collected = 2,
    /// <summary>مرتجع: bounced, reason recorded, debt back as it was (T-BNK-02b).</summary>
    Bounced = 3
}

public enum DocumentKind
{
    SalesInvoice = 1,
    PurchaseInvoice = 2,
    SalesReturn = 3,
    PurchaseReturn = 4,
    PaymentVoucher = 5,
    StocktakingSession = 6,
    /// <summary>Opening balances entered directly (seed/migration), not a posted document.</summary>
    OpeningBalance = 7,
    ExpenseVoucher = 8,
    IncomeVoucher = 9,
    StockTransfer = 10,
    TreasuryTransfer = 11,
    /// <summary>One-time zeroing of old negative stock balances (audit entries only, not numbered).</summary>
    StockCorrection = 12
}
