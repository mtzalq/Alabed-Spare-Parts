# Backend conservation candidate (PO-58) - NOT SHIPPED, unreviewed
Base: wip27 + v37 candidate (schema15). Windows/UI not run. Posted editing stays off until independently verified.

Rule: stamped StockMovements.CostAmount (schema15 column) is the sole authoritative outflow value (SaleIssue, PurchaseReturnIssue, TransferOut, StockAdjustment shortage).
- StockLedger.ExactOutgoingAmount: full draw = exact remaining pool value; partial = round(qty x pool / onHand) once, clamped to min(.., max(pool,0)). unitCost is display only.
- StockLedger.Replay: stamped outflow deducts the stamp; NULL (legacy) keeps the old average path. No rewriting of old rows.
- Pool with unknown-cost units (PO-10): no stamp, old flagged path unchanged (profit-unknown display preserved).
- TransferIn carries the identical signed value TransferOut deducted. Voids/returns re-add the original stamp.
- Reports read CostAmount, never unit x qty, when stamped.
Tests: Infra 342/342, Domain 42/42. ConservationTests (6) new; tester Conservation/Valuation extras and supervisor Scratch file included. Scratch X2/X6/X7 were characterization of the old residue (+1/+1000/+1); flipped to exact 0 / 301000, no tolerance.
Open: SQL Server concurrent-outflow serialization (not executed); migration tests fresh + upgrade14->15 only as in v37; stamp needs schema15 so this sits on the v37 line, not schema14.

## Merge update (v36c/d/e + return exhaustion)
Merged wip27->wip35 backend changes (v36c/d/e) into this tree. Linked purchase return: stamp = round(qty x attributable receipt unit cost), clamped to pool; a return that empties the pool takes the exact remainder; ambiguity refuses (v36d). Unlinked: pool share. Sales return: v37 source-line allocation; legacy unkeyed rows use v36d provable-or-refuse.
Infra 367/369, Domain 42/42. RED (kept, unrelaxed):
1. ReturnSourceIntegrityTests.Ambiguous_same_quantity_different_cost_sales_lines_refuse_before_numbering: premise is schema14 (no line key). On v37 the issues carry SourceLineId so the return is provable, not ambiguous. Added ConservationReturnTests.Legacy_unkeyed_ambiguous_sales_lines_still_refuse (green) for the legacy shape.
2. PurchaseReturnCostExtraTests.Legacy_receipt_with_unknown_cost_falls_back_to_the_source_lines_cost: expects a source-price fallback, which conflicts with the parent gate (no source-price fallback for unknown legacy cost). Result is unknown cost (null), flagged.
New: ConservationReturnTests (5): buy/return-all zero, split returns zero, sell-all/return/resell, near-zero legacy+stamped mix, legacy ambiguity refusal.

## Gate fixes (supervisor A-D)
A) StockMovement.MarkUnstamped(): outflow/transfer from an unknown-cost pool keeps CostAmount NULL and CostUnknown=true (ctor auto-stamp from the fallback unit cost no longer applies). Applied in SalesInvoice post, SalesReturn void, PurchaseReturn, WarehouseTransfer (out and in). Test: ConservationReturnTests.Sale_from_an_unknown_cost_pool_keeps_a_null_stamp_and_the_unknown_flag (G7 scenario).
B) ReturnSourceIntegrityTests ambiguous test rewritten to per-line attribution success on v37 (costed pool); legacy NULL-key refusal pinned by ConservationReturnTests.
C) PurchaseReturnCostExtraTests unknown-cost test now asserts null stamp + CostUnknown (renamed ..._stays_unstamped_and_flagged). Tester owns the file: coordinate.
D) Unlinked purchase returns: the document shows the manual price; the ledger stamps the pool share (exact, clamped). Documented behavior.
Counts: Infra 378/378, Domain 42/42. Supervisor gate files included: ScratchConservationGateTests, ScratchConservationConcurrency.

## PO-59 / PO-60 (purchase void guard, clamp variance)
PO-59: PurchaseInvoiceService.VoidAsync refuses (before any change) when reversing the receipts at original cost would take the pool quantity or raw value below zero (StockLedger.CanRemove, uses new StockPosition.RawValue). Arabic text as ruled. Exact unwinds are unchanged. Audit: SalesReturnService.VoidAsync got the same value check (own message: "المرتجع ده مينفعش يتلغي لأن جزء من بضاعته اتصرف وقيمته دخلت في التكلفة.", PO to confirm wording); value-only repro test passes (refused). Purchase-return void only adds value: no hole. Replay clamp is defensive: ConservationTests.MeasureAsync now asserts RawValue >= 0 on every stamped scenario.
PO-60: linked purchase return still posts. When the clamp binds (pool value < receipt-attributed value), the stock deducts the clamped pool value; PurchaseReturns.ValuationVariance (schema15 column, INTEGER NOT NULL DEFAULT 0, added idempotently to fresh, 14->15 and existing unreleased 15 DBs) = supplier credit (line total) - stock removed, summed over clamped lines. PurchaseReturnService.GetValuationVarianceNoteAsync(returnId) returns the Arabic line ("فرق تقييم: المورد هيخصم 300.00 والمخزون نزل 200.00، الفرق 100.00 لصالحك") for the document and confirmation; null when zero. WPF must call it after PostAsync and show it.
Which is it (PO vs supervisor): both are right about different things. Stock/ledger identity is exact: with buy 10@30 + 10@10, sell 10 (stamp 20000), linked return of the 30.00 receipt: stock removed 20000, pool 0/0, no conservation residue. The supplier side is NOT identical: the supplier credit is 30000, so a real 10000 difference exists between credit and stock value. It does not vanish; it is an attribution approximation on the supplier side, carried as the stored variance.
Follow-up registered (not landed): profit-report line "فروق تقييم مرتجعات شراء" summing ValuationVariance; the confirmation text note is only computed for single-pool totals (credit = return total, stock removed = stamped issues), exact for the PO scenario.
Still open: SQL Server re-check under lock for the void guard and concurrent outflows; SQL Server DDL for PurchaseReturns.ValuationVariance not executed.
Counts: Infra 383/383, Domain 42/42.

## Round 3 (PO confirmations on fc1de104)
- Sales-return void refusal now: "المرتجع ده مينفعش يتلغي لأن جزء من بضاعته اتصرف وقيمته دخل في التكلفة. لو التسجيل كان غلط، صحح بمستند جديد حسب اللي حصل فعلا (مش بإلغاء المرتجع)." Purchase-invoice void text already carries reason + road.
- Variance is DOCUMENT level (PO): when any linked line's clamp bound, PurchaseReturns.ValuationVariance = return total (credited prices) - sum of the stamped issues of this return. GetValuationVarianceNoteAsync uses credit = Total, stock removed = Total - variance. (An earlier per-line design was dropped; no PurchaseReturnLines column.)
- Same-product lines in one return now see each other's pending deduction (PurchaseReturnService keeps a pending list, like sales posting). MANDATORY test: MultiLineReturnVarianceTests.Two_lines_of_the_same_product_see_each_others_deduction_and_the_note_matches (pool 6/13200, two 3-unit lines at 9000 each: stamps 9000 + 4200, never above the pool, variance 4800, note 180.00/132.00/48.00). Verified red when the pending-visibility fix is removed.
- Counts: Infra 384/384, Domain 42/42.

## WPF hook list for GetValuationVarianceNoteAsync (next WPF round; backend does not touch WPF)
1. Rewaq.Composition/ScopedPurchaseReturnGateway: CreateAndPostAsync returns only the number. Add a gateway method (or an extra out value) that returns the note after PostAsync: `PurchaseReturnService.GetValuationVarianceNoteAsync(returnId)`; the posted return id is available inside the gateway. Returns null when there is no variance.
2. Rewaq.Presentation.Core/Returns/PurchaseReturnViewModel: show the note (a) in the post-confirmation message and (b) as a plain line on the posted document view when non-null. Re-load for an already posted return by calling the same method with its id.
3. Print/preview: no purchase-return print exists in Rewaq.Printing (InvoicePrint/TablePrint only). If a preview/print is added, include the note line under the totals.
4. Reports: profit-report line "فروق تقييم مرتجعات شراء" = sum of PurchaseReturns.ValuationVariance for posted, non-voided returns in the period: follow-up, not landed.
5. Refusal texts: purchase-invoice void and sales-return void now throw DomainException with reason + road; WPF shows exception text as is.

## Round 4 (PO-61/62/63 + tester files)
- PO-61: voiding a purchase return restores exactly the stamps its own issues deducted (-CostAmount of the original issue), never receipt cost; unstamped unknown-cost issues restore unstamped+flagged. Pool returns to its pre-return value (10/20000 in the supervisor repro). ValuationVariance stays on the voided document as audit history; report lines must filter Status = Posted (follow-up line not landed). The earlier "clear variance on void" was reverted.
- PO-62 purchase-void refusal (final text): "الفاتورة دي مينفعش تتلغي لأن جزء من بضاعتها اتصرف وقيمته دخل في التكلفة. لو البضاعة راجعة للمورد اعمل مرتجع مشتريات، ولو الفاتورة نفسها متسجلة غلط اعمل مرتجع للفاتورة الغلط وسجّل الصح من الأول."
- PO-63: variance = return total - sum of stamped issues, on EVERY purchase return (linked and unlinked), stored when nonzero; skipped only when an issue is unstamped (unknown-cost pool). Sign branch tested: UnlinkedReturnVarianceTests (favourable 5000 "لصالحك", adverse -4000 "ضدك", equal -> none).
- Merged tester files: VoidConservationReproTests, Schema15ConservationUpgradeTests, AdversarialConservationTests, ValuationExtraTests (tolerance removed). Supervisor ScratchClampVoidTests now asserts pool 10/20000 + status Voided + variance kept.
- Counts: Infra 404/404, Domain 42/42.

## Round 5 (profit-report line + mutation proofs)
- SalesProfitReport.PurchaseReturnValuationVariance (signed Money, trailing default field). ReportsService takes optional last ctor param IPurchaseReturnRepository; sum of ValuationVariance over Posted returns dated in [from,to]. Voided, out-of-period and zero-variance returns add nothing; no repo = zero.
- WPF/composition: pass IPurchaseReturnRepository to ReportsService and show the line "فروق تقييم مرتجعات شراء" (signed) when nonzero. Not wired or run by backend.
- Mutation proofs (all reverted): void restore without stamp -> LinkedReturnClampVarianceTests red; Math.Max(0,..) on variance -> Unlinked_manual_price_below_the_pool_share_stores_an_adverse_variance red; multi-line pending-visibility fix -> red.
- Results: Infra 405/405, Domain 42/42. Windows, UI, SQL Server NOT run.

## Round 6
- Tester's current 8-test VoidConservationReproTests merged unmodified (ff790826).
- ReturnAmbiguityExtraTests (v36d) premise updated for v37: its two tests now build legacy-shaped rows (SourceLineId/CostAmount NULL); refusals unchanged.
- Results: Infra 412/412, Domain 42/42. Windows, UI, SQL Server NOT run.
