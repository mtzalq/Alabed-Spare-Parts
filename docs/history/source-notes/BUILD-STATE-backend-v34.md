# Backend v34 (on v1.33-wip10) — wall-clock document times + purchase cost + named prices

## Time-of-day storage flip (tester bug, decision relayed by supervisor)
- v33 stored UTC and converted at the boundary; ToLocal glued the local date to the UTC
  time-of-day and was lossy around DST changes. FLIPPED: the picked wall-clock time is stored
  as-is, no conversion anywhere. DocumentTime.ToUtc/ToLocal keep their shipped signatures but are
  pass-throughs; a null picked time defaults to the app clock's time of day (tester contract:
  TimeOfDayExtraTests.Null_time_means_now... expects the UTC clock's time).
- v12 migration backfill now converts CreatedAt once: time(CreatedAt, 'localtime').
- Null picked time defaults to the machine's LOCAL wall-clock now (main-agent default (not an owner quote), overridable by the owner, 3:23,
  supersedes the tester's first UTC contract; the tester's null test adapted zone-aware until
  their rewrite lands).
- NOTE for dev databases that already applied the wip10 v12 backfill: they hold UTC times.
  Fix once per table: UPDATE SalesInvoices SET TimeUtc = time(datetime(Date || 'T' || TimeUtc || '+00:00'), 'localtime') WHERE TimeUtc IS NOT NULL; (same for PurchaseInvoices, PartyPayments) - or recreate the DB.
- Column/property names stay TimeUtc (the shipped name); semantics are wall clock. Renaming would
  need another migration for zero behavior gain.
- Tester tests dropped in unmodified: TimeOfDayExtraTests.cs (5 theories + null contract), green.

## Item card extras (WPF dev request)
- Product.DefaultPurchaseCost: Money? (piastres, base unit), guarded non-negative
  ("تكلفة الشراء ..."). Schema v13 "product-default-purchase-cost": Products.DefaultPurchaseCost
  INTEGER NULL. CurrentSchemaVersion = 13.
  - CreateProductAsync(..., ct, purchaseCost: decimal? = null) and
    UpdateProductAsync(..., ct, purchaseCost: decimal? = null) - both appended AFTER ct so all
    existing callers compile unchanged; null on update leaves the stored cost untouched.
  - Read: the entity property (the product card gateway already reads the entity).
  - NOT done (needs a decision): auto-refresh on posted purchase. Proposal: on post, set it from
    each line's base-unit cost (latest line wins). Say the word and it ships with tests.
- Named sale prices in one go (per price list per unit):
  - GetProductPricesAsync(productId) -> ProductUnitPriceRow(ProductUnitId, UnitName, IsBase,
    PriceListId, PriceListName, SalePrice): every price cell of the product, base unit first.
  - SetProductPricesAsync(productId, IReadOnlyList<SetProductPriceInput>) where
    SetProductPriceInput(ProductUnitId, PriceListId, decimal? SalePrice): upserts each cell;
    SalePrice null REMOVES that cell's row. All cells validate (unit belongs to product
    "الوحدة لا تنتمي للصنف.", list exists, non-negative price) BEFORE any write; one save.
  - Repo: ListPricesForProductAsync + RemovePrice.
- Tests: 3 new (ProductPricesTests): cost create/update/clear-skip/negative refusal; prices
  set+list+upsert+remove+wrong-unit atomic refusal; v1.4 -> v13 upgrade keeps NULL cost.
- Full suite on wip10: Infra 280/280 green.

## v34c addendum — clear purchase cost
- UpdateProductAsync(..., ct, purchaseCost: null, clearPurchaseCost: true) clears the stored
  DefaultPurchaseCost. Passing both a value and the flag is refused:
  "حدد تكلفة شراء أو امسحها، مش الاتنين مع بعض." Test in ProductPricesTests.
