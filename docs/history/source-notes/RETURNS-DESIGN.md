# Returns design (RET-01..07) - working note for next session

Spec: spec v0.3 section 8 (lines 142-157 of Rewaq_Functional_Spec_v0.3-028d94ce.md). PO: D-17 (optional link), PO-08 (P-04 refund choice), PO-26 (integer math), PO-04 (number at post), PO-20/21 (posted immutable, void = reverse movements).

## Entities (Rewaq.Domain/Entities/Returns/)
- SalesReturn: Date, CustomerId, WarehouseId, SalesInvoiceId? (D-17 optional link), Status Draft/Posted/Voided, Number (sequence SR at post), Reason (string?, mandatory at post - RET-07), RefundMethod? (CreditBalance | CashRefund - chosen at post, RET-03/PO-08), totals (Subtotal/Discount/Total like invoice, likely no invoice-level discount - keep line-level only, check spec), ReceivedAmount not applicable. PostedAt/VoidedAt/VoidReason. AddLine enforces: linked -> price+discount forced from original line, qty cap enforced at POST (sold - previously returned, T-RET-02a/T-RET-06a); unlinked -> manual price.
- SalesReturnLine: ProductId, ProductUnitId, ProductName snapshot, Quantity, BaseQuantity, UnitPrice, DiscountKind/Value, LineTotal, BatchId?, SourceInvoiceLineId?.
- PurchaseReturn + PurchaseReturnLine mirror (supplier, outgoing movement, expense of stock at cost).
- Add DocumentKind.SalesReturn/PurchaseReturn already exist in enum (verify).

## Posting (SalesReturnService.PostAsync)
1. Draft + lines + Reason required (T-RET-07a).
2. Linked: per line check qty <= original qty - sum(posted returns for that source line) (needs query: posted returns with lines by source line id).
3. Stock (if tracking): StockMovement positive BaseQuantity, MovementType SalesReturn (add enum value), UnitCost = original line cost if linked else current avg/last cost, CostUnknown fallback like purchase posting. BAT-06: linked -> suggest original batch (line.BatchId default from source line), tracked items must specify batch.
4. Financial: ledger credit for customer = Total (PartyLedgerService already expects returns: "balance = opening + invoices - returns - payments"). CashRefund -> also create PartyPayment Direction.Out for Total allocated?? (T-RET-03b: disbursement voucher from treasury, debt decreases by return amount; payment-out nets the credit so a paid cash customer ends at 0). PaymentAllocation only allows SalesInvoice/PurchasePurchaseInvoice kinds - refund payment likely UNALLOCATED (party-level debit), simplest consistent with ledger math: return credit reduces balance, payment-out raises it back for refund case.
5. Number at post (PO-04), audit entry (AuditLog Action "post" DocumentKind SalesReturn), one commit.
6. Void: only when no refund payment created? Or void refund payment too (like G63 atomic). Decide: VoidAsync refuses if cash-refund payment exists; VoidWithRefundAsync voids both atomically (mirrors G63 decision).

## PurchaseReturnService mirrors: stock negative movement, supplier balance credit, refund = cash-in voucher.

## Tests (T-RET-02a/02b/03a/03b/06a/07a + stock movement sign + ledger effect T-GEN-03a extension)
