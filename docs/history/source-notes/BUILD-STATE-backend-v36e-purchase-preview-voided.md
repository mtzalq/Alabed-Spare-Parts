# v36e schema14 read-only purchase preview parity
Base: wip27 + v36c purchase-history read. Separate from v36d return repair and from v37/schema15.

Change: PurchaseInvoiceService.GetPostedForPreviewAsync(Guid invoiceId, ct) now returns a posted OR voided (canceled) purchase invoice with its stored lines, matching the sales archive where a voided invoice keeps its number and stays printable. Drafts and unknown ids still return null. Nothing in this path mutates the document, and the supplier brief stays posted-only.

Why: v36c rejected voided purchases, so a canceled purchase could not be previewed or reprinted although its snapshot is preserved.

RAN on wip27+v36c+v36e: full Infrastructure316/316, zero skipped. New case: after void, preview returns Status Voided, same Number, VoidReason, SupplierInvoiceNumber, stored Time, Total 2000, OtherCharges 700, GrandTotal 2700, PaidAmount 0, line UnitCost 1000 and stored product name; previewing again leaves the document unchanged; brief for that supplier is empty; a draft and an unknown id still return null. The earlier v36c assertion that voided -> null was intentionally changed and renamed with it.

WPF notes: map Status to a visible "ملغاة" marker in the preview/print header; do not offer edit or void actions from a canceled preview. Print mapping still belongs to Composition. Voided purchases still do not appear in supplier briefs by design.
No schema change, no financial logic change, no registration change.
