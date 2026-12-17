# v36c purchase-history read patch, schema14 only
Base: cumulative wip27. Separate from v37 posted-edit/schema15 candidate.

PurchaseInvoiceService.GetSupplierInvoiceBriefAsync(Guid supplierId, int take=10, CancellationToken ct=default)
returns IReadOnlyList<SupplierInvoiceBrief>. Fields match customer brief names: InvoiceId, Number, Date, Time, ItemCount, Total. Total is purchase GrandTotal including OtherCharges; item count is number of lines. Take clamps1..100. Only supplier's posted invoices, newest document date/time first, then creation. Purchase SearchAsync now orders by TimeUtc within the same date as well.

PurchaseInvoiceService.GetPostedForPreviewAsync(Guid invoiceId, CancellationToken ct=default)
returns PurchaseInvoice? with stored lines. Draft/voided/unknown -> null. Historical snapshot fields remain on lines; no catalog replacement or pricing recomputation. Print mapping belongs to Composition/WPF lane. Map Total versus GrandTotal/OtherCharges explicitly, use persisted PaidAmount, and do not invent received/change fields (purchase entity has none).

No schema change, no mutations, no registration required for existing PurchaseInvoiceService. The returned domain object is for rendering only, not an edit contract. Existing GetWithLinesAsync can serve other historical views if voided documents need display; this method intentionally serves posted-only brief navigation.

Ran two SQLite tests: supplier isolation, date/time ordering, limits and empty results, excluding drafts/voids, count/number/total including charges; full stored preview/time/unit/cost/notes/charges and null cases.2/2 pass. Infrastructure project compiles. No Windows or print rendering test performed. Full regression suite not rerun for this isolated read patch; independent gate required. Avoid overwriting newer Dtos/Repositories additions: scoped diff also provided.
