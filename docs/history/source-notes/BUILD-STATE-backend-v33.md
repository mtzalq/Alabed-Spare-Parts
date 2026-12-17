# Rewaq backend - build state

## Current state (refreshed at v27, 2026-11-27)

### What exists (compiles, .NET 10, `dotnet build Rewaq.slnx` green)
- **Rewaq.Domain**: Money (long piastres, PO-26) + Quantity (long thousandths), half-away-from-zero
  rounding (GEN-05); catalog (units, categories, products + units/aliases/barcodes, price lists,
  parties + opening balances, payment methods with IsCash, warehouses); documents: sales/purchase
  invoices + lines (header discount via largest-remainder DIS-02, OtherCharges PO-11), sales/purchase
  returns with per-line InvoiceDiscountShare (v24/v25 apportionment), party payments + allocations,
  expenses + categories, income vouchers, cheques, treasury transfers, stock transfers, stock-count
  sessions, installments, stock movements + batches, audit/message/reminder/log entities, document
  sequences (PO-04).
- **Rewaq.Application**: ports + DTOs + services: Catalog, Settings, SalesInvoice (+ validator
  SAL-17), PurchaseInvoice, SalesReturn, PurchaseReturn, Payment, PartyLedger (GEN-03), Cheque
  (BNK, incl. collect/bounce), Expense, IncomeVoucher, TreasuryTransfer, WarehouseTransfer,
  StockCount, Installment, Inventory (FEFO BAT-02), PartyStatement/Reports (RPT-01..12: sales-and-
  profit with DEF-95 unknown-cost handling, purchases, debt aging LED-03, stock valuation, item
  movements, daily treasury, income statement RPT-09, balance sheet, expiring batches BAT-03,
  due installments PAY-04, low stock, top items), Dashboard (DSH-01..04), ReportExport (xlsx/csv
  via ClosedXML, MIT), ItemImporter, and InputGuards (v27: every public entry point refuses bad
  numbers/text with a clean Arabic DomainException before any write).
- **Rewaq.Infrastructure**: RewaqDbContext + configurations + repositories, UnitOfWork, SystemClock,
  PostedDocumentGuards (PO-20 triggers, both dialects), RewaqDbSeeder (starter rows only on real
  DBs; demo set only in training mode), SchemaUpgrades v2..v10 ladder (PRAGMA user_version).
- **Rewaq.Composition**: AppHost (guard, EnsureCreated, upgrade ladder, starter seed, demo only in
  training), BackupService (raw db+-wal/-shm copy/restore with corruption + newer-version guards;
  schema-version check aliases SchemaUpgrades.CurrentSchemaVersion).

### Schema version
- PRAGMA user_version = 10 (SchemaUpgrades.CurrentSchemaVersion). v1 = the frozen v1.4-era schema
  (tests/Rewaq.Infrastructure.Tests/Assets/schema-v1.4.sql); v2..v10 are the ordered idempotent
  steps in SchemaUpgrades.Steps. BackupService refuses backups from a newer version.

### Tests (all real, all passing): 399 total
- Rewaq.Domain.Tests: 42. Rewaq.Infrastructure.Tests: 242 (posting flows, returns + apportionment,
  void chains, cheques, expenses/incomes, transfers, counts, installments, aging, dashboard,
  reports, 30-day shop scenario with full tie-outs, report edge cases, frozen-snapshot schema
  upgrade, report export round-trips, fuzz/boundary sweep, hardening/perf/concurrency/restore).
- Rewaq.Presentation.Core.Tests: 73. Rewaq.Printing.Tests: 42.

### Known limits (documented, not bugs)
- Money inputs are capped at 1e12 pounds and quantities at 1e9 base units per entry (InputGuards);
  beyond that is a data-entry bug, and the caps keep long arithmetic far from overflow.
- Display texts cap at 200 chars (names), 50 (codes/numbers), 2000 (notes); SQLite ignores EF
  max-length, so the service layer enforces them for cross-provider consistency.
- Single-user desktop: two simultaneous posts over one document kind fail the loser cleanly
  (unique Number index); no retry UX.
- Treasury/warehouse transfers have no void by design; correct with a reverse transfer.
- Backups are plain files next to the database (readable by anyone with the machine); encrypted
  export deferred (v26 note) - use disk encryption for the Backups folder.
- SQL Server dialect: schema upgrades and PO-20 triggers ship as scripts gated on the
  Windows/Testcontainers leg; only SQLite is exercised here.

### Not built (hand-off to the next round)
- **Serial numbers**: no serial entity or tracking anywhere; batches (StockBatch) exist, serials do not.
- **Batch-aware returns**: return lines can carry a BatchId, but there is no "return into the same
  batch" enforcement or batch-cost matching on returns - a returned unit re-enters at the cost it
  left at (ledger convention), not at its batch's cost.
- **Saved report shortcuts**: reports are computed live per call (GEN-03); there is no saved/named
  report view, no pinned filters, no scheduling.
- **Installment voiding**: an installment schedule can be replaced until fully paid, but there is
  no void-with-audit-trail for a schedule on a paid/partially-paid invoice.
- **Transfer voids**: treasury and warehouse transfers have no void by design; the correction path
  is a reverse transfer. If the product wants undo-with-reason, that is a new feature.
- **Bank account entity**: money containers are PaymentMethods (IsCash flag). There is no separate
  bank-account aggregate (account number, branch, reconciliation). Cheques carry bank name as text.
- **Backup encryption**: deferred (v26 note) - plain files next to the database.

### Where the decisions live
- **PO list (product-owner decisions)**: the DECISIONS document maintained by the PO (Po decisions
  are cited inline in code comments and commit notes as PO-xx). Each slice entry below names the
  PO/DEF/G/T/SAL/PUR/... ids it implements, and the spec is Rewaq_Functional_Spec_v0.3.
- **Design decisions taken during the build**: the slice log below (## Slice N entries) - each
  entry records the decision, the alternatives, and the tests that pin it. Notable ones: return
  discount apportionment (slices 24/25, PO decision 2026-11-27), transfer no-void (slice 21),
  treasury-transfer balance not enforced (slice 21), starter-seed vs demo data (slice 23),
  backup encryption deferred (slice 26), input caps (slice 27).
- **Arabic refusal messages**: in the services named by each slice entry; InputGuards.cs collects
  the v27 boundary messages in one place.

---

# Rewaq backend - build state (slice 1)

## What exists (compiles, .NET 10, `dotnet build Rewaq.slnx` green)
- Rewaq.Domain: Money (long piastres, PO-26), Quantity (long thousandths, PO-26), enums,
  Units/Categories/Products/ProductUnits, Pricing (PriceList/ProductUnitPrice per D-10),
  Parties + opening balances, PaymentMethods, Warehouses, AppSettings, DocumentSequences (PO-04),
  StockBatch + StockMovement (PO-10 unknown cost, T-INV-05b), SalesInvoice/PurchaseInvoice + lines
  (PO-11 OtherCharges, T-PUR-01a), PartyPayment + allocations (T-PAY-02).
  Services: InvoicePricing (DIS-03 order, GEN-05 half-away-from-zero, largest-remainder),
  StockLedger (replay costing, WAC + last-purchase).
- Rewaq.Application: ports (repos + IUnitOfWork + ISystemClock), DTOs,
  SettingsService, CatalogService, SalesInvoiceService (number-at-post PO-04, T-INV-03a
  negative-stock block, GEN-08 warnings, SAL-04 full-cash, PO-25 price-suggestion chain,
  PO-21 void = reversal dated today, block void while payments allocated),
  PurchaseInvoiceService (PO-01 batch upsert at post, T-INV-05b reversal at original cost),
  PaymentService (T-PAY-02/03), PartyLedgerService (GEN-03 running balance),
  InventoryService.
- Rewaq.Infrastructure: RewaqDbContext (all sets), value converters Money/Quantity <-> long,
  configurations (unique indexes, Restrict FKs, Cascade lines), repositories, UnitOfWork,
  SystemClock, PostedDocumentGuards: PO-20 triggers in BOTH dialects (DEF-49): SQLite applied
  + tested here; T-SQL script ships for the Windows/Testcontainers gate.

## Tests (all real, all passing)
- Rewaq.Domain.Tests: 18 passed (T-GEN-05a, T-SAL-01a, T-DIS-03a, PO-20 domain guard,
  T-PUR-01a, PO-14, PO-04 sequence, T-INV-05a/b, PO-10, T-PAY-02a/02b/03a).
- Rewaq.Infrastructure.Tests: 3 passed - full slice on real SQLite (purchase x2 -> sale ->
  stock position/WAC -> payments -> ledger statement -> GEN-08b credit-limit warning ->
  P-04 void-payments-then-void-invoice -> stock restored), PO-25 suggestion chain,
  PO-20 SQLite trigger blocks column edits on posted docs and allows engine updates.

## Deviations / assumptions to confirm
- Product/ProductUnit carry no price fields (D-10): prices live in ProductUnitPrice only.
- Purchase reversal cost basis = line net (LineTotal / BaseQuantity).
- FirstOrDefaultAsync on Money: a real 0-price last-price line reads as "no price" (slice-1 acceptable).
- Void of a paid invoice is rejected until its payments are voided (P-04 refund/credit flow is a later slice).
- PO-20 T-SQL trigger is written but untested here (no SQL Server in sandbox).

## Received, not yet reconciled (next steps)
- Spec v0.3 + DB v0.4 supersede v0.2/v0.3 (money/qty integer confirmed; "basis points for
  percent discounts" needs a check against current percent handling). Build 1 = spec section 23.
- DECISIONS now PO-01..45 (PO-45: import = 1083 items verbatim-merged, near-spelling merge
  suggestions, duplicates-review screen).
- Architecture plan v8.3, seed design v3, XAML drop 2 (binding names).
- Owner order: trial build first (PO-36: PO-35a items 1-6 + 12, training mode, failed-scan
  quick-add, real item file). Spare-parts names file staged at tests/testdata/spare-parts-names.txt;
  dedupe/import analysis pending.

## Slice 2 (this zip)
- GEN-10/T-SAL-41a: VoidInvoiceWithPaymentsAsync (atomic invoice+payments void, one commit); VoidAsync keeps refusing paid invoices. GAP: no AuditLog entity in DB v0.4 - linkage is shared reason+timestamp; confirm whether an audit table is wanted.
- T-SAL-09b: ChangeGiven never negative (null when received < total); received < total refused by default, AllowCreditRemainder switch posts partial payment + credit remainder.
- SAL-17: SalesInvoiceValidator aggregates all bad lines into one Arabic message at post.
- DEF-44: CashReceived renamed to ReceivedAmount (stored); change derived. DEF-15: MaxStock removed.
- Search: ArabicNormalizer + ArabicSearchIndex (Domain), ICatalogRepository.SearchProductsAsync (names + aliases), Composition.RepositoryProductSearch implements IProductSearch (lazy in-memory index, Invalidate() after catalog writes), wired in AppHost.
- Import: ItemImporter - verbatim merge after whitespace cleaning (G54), near-spelling suggestions only. Real file: 2036 -> 1083, 438 repeated names, 0 suggestions, 8 double-space rows cleaned, count unchanged.
- Seeder: RewaqDbSeeder (Infrastructure) - owner's 1083 items, deterministic invented prices/costs/stock (Random(1984)), spare-parts units piece/box/carton, 8 customers + cash customer, 5 suppliers, ~12 purchases, ~25 sales (2 drafts, 1 voided with reason via the atomic API), ~15 payments, opening stock at firstLaunch-30 (DEF-58 offsets), TrialMode setting on. Skips when seeded/non-empty. AppHost.InitializeDatabaseAsync seeds on first launch when owner_items.txt sits next to the app. Invariant test proves: 1083 products, stock never negative, paid <= total, voided keeps number+reason, ledger recomputes.
- DB v0.4 entities: ProductAlias, ExpenseCategory, MessageTemplate, MessageLog, Reminder, DrawerCountSession.
- REAL BUG FIXED: EF treated Guid-keyed children added to a tracked graph as Modified (insert became UPDATE, 0 rows). All Id keys now ValueGeneratedNever in OnModelCreating. This also fixed draft line edits and payment allocations on tracked parents.
- G62 host DI test (resolves all services, ValidateScopes on). G63 atomic cancel test. G54/55/57 extras. Engineer's SalesPostingTests + MoneyEntryTests integrated.
- Totals: Domain 36, Infrastructure 25, Presentation.Core 50 = 111 tests, all passing. Full solution builds on Linux with -p:EnableWindowsTargeting=true.

## Slice 4 (this zip)
- AuditLog entity + table (who/when/action/doc/linked docs/reason, GEN-10). Written by: sales post, sales void, atomic void-with-payments (linked = payment ids), payment void. Services take an optional IAuditLogRepository so older constructions still compile; AppHost registers it.
- SYS-08: BackupService (Composition) - one-click copy + size verification; BackupFailure warns, never blocks closing (T-SYS-08a).
- SYS-09: TrainingDatabase (Composition) - separate training DB file; wipe deletes db + -wal/-shm only, trial settings untouched (T-SYS-09a backend half; banner is UI).
- Tests now: Domain 36, Infrastructure 29, Presentation.Core 50 = 115, all passing.

## Slice 5 (SAL-16/15 helpers, trial build)
- SAL-16: SalesInvoice.AddOrIncrementLine + SalesInvoiceService.AddOrIncrementLineAsync - a scan of an item already on the draft merges into that line (same product/unit/price, no discount/batch/note); anything else adds a new line. T-SAL-16 style tests prove merge and non-merge.
- SAL-15: CatalogService.GetOrCreateCashCustomerAsync - finds or creates عميل نقدي (seeder already makes it as C-000), so quick sale always has a real customer for the ledger.
- Tests now: Domain 36, Infrastructure 32, Presentation.Core 50 = 118, all passing.

## Slice 6 (rebase onto WPF v0.6)
- Rebased slices 3-5 onto rewaq-solution-with-wpf-v0.6: backend files carried forward (Domain/Application/Infrastructure/Composition + backend tests), WPF-lane files kept from v0.6 (Presentation, Presentation.Core, ShellViewModel, csproj, CompositionTests). v0.6 Presentation.csproj now ships owner_items.txt itself; duplicate link removed from my side.
- Tests on merged tree: Domain 36, Infrastructure 32, Presentation.Core 51 = 119, all passing.

## Slice 7 (rebase onto WPF v0.7 + backup/wipe review fixes)
- BackupService: SQLite online backup (BackupDatabase) instead of byte-copy - WAL-resident rows included (test engineer's find); verification = page-count match + integrity_check. BackupWalTests integrated unskipped.
- TrainingDatabase.Wipe: real-DB path guard (normalized comparison, refuses aliases) + side-by-side survival tests (supervisor ask).
- v0.7 kept for WPF lane: AppMode/training flag wiring, QuickAddGateway (SAL-18/34 failed-scan quick add against CatalogService), Splash, quick-add tests, SeederDeterminismTests.
- Tests on merged tree: Domain 36, Infrastructure 37, Presentation.Core 59 = 132, all passing.
- Returns work deliberately NOT in this zip (parent: keep separate until trial merge is out).

## Slice 8 (rebase onto WPF v0.8 + barcode index + returns backend)
- SchemaUpgrades.EnsureProductBarcodeUniqueIndexAsync + filtered unique index ux_products_barcode (non-null); legacy duplicates skip the index instead of crashing startup. ProductBarcodeIndexTests (4).
- Returns backend complete (RET-01..07): SalesReturn/PurchaseReturn + lines, repositories, EF configs, PO-20 guards extended to returns tables (own column set), PartyLedgerService includes posted returns (مرتجع بيع credit / مرتجع شراء debit), services with D-17 optional link, T-RET-02b price inheritance, RET-06 quantity cap at posting, RET-03 settlement (CreditBalance | CashRefund disbursement/receipt voucher), RET-04 reverse movements at original cost, reason mandatory (RET-07), numbering at post (PO-04), audit entries, validation before numbering (a refused post consumes no number). SalesReturnTests: T-RET-02a/02b/03a/03b/07a + movement/cost test.
- v0.8 kept for WPF lane: gateway barcode duplicate check, collision-proof quick-add codes, SAL-15 default cash customer wired in ScopedSalesInvoiceGateway (uses GetOrCreateCashCustomerAsync), QuickAddGatewayTests, quick-add extra tests.
- Tests on merged tree: Domain 36, Infrastructure 53, Presentation.Core 61 = 150, all passing.

## Slice 9 (rebase onto WPF v1.0 + refund guard + BalanceNote)
- Cash-refund guard (product-owner call): cash refund refuses when the customer still owes (sales) or we still owe the supplier (purchase), clear Arabic message, settles as credit instead; validation runs before numbering so no sequence number is consumed. Test: Cash_refund_is_refused_while_the_customer_still_owes.
- PartyLedgerService.GetDocumentBalanceNoteAsync(partyId, documentId) -> DocumentBalanceNote(PreviousBalance, BalanceAfter) for the print footer; repos nullable so partial ledgers (one side) work.
- Tests: Domain 36, Infrastructure 56, Presentation.Core 69, Printing 20 = 181, all passing on the merged v1.0 tree.

## Slice 10 (code-review fixes, on v1.0)
- #1 HIGH: PaymentService allocation validates party match + direction-kind match (receipt->sales of same customer, disbursement->purchase of same supplier), all allocations validated before the voucher number is taken (PO-04).
- #2 MEDIUM: void reversal pairs each line with the earliest unmatched original movement (same product+batch), no longer LastOrDefault.
- #3 HIGH: search index cache confirmed (was already cached) + invalidation wired from quick-add; GetAllBalancesAsync N+1 replaced by grouped in-memory totals (one list per doc kind); indexes added: Status/CustomerId/SupplierId/Date on invoices, returns, payments; ProductUnits.Barcode filtered index.
- #4 LOW: GetLastSalePrice/GetLastPurchaseCost use Money? (stored 0 = real value, not missing); backup filenames suffix on same-second collision; retention prunes to newest 30 (PruneOldBackups, never throws).
- Tests: 186/186 (Domain 36, Infrastructure 61, Presentation.Core 69, Printing 20).

## Slice 12 (2026-11-27 ~02:22 EET) - rebased on WPF v1.4
- Stock review items (approved 02:13): one replay per product per posting in SalesInvoiceService.PostAsync (movement cache; semantics unchanged); StockLedger.CurrentUnitCostWithFallback - unknown/zero average falls back to last purchase cost with a visible CostUnknown flag, never silent. Tests: ValuationFallbackTests (2).
- EXP-01/02/04: ExpenseCategory (user-editable list, whitespace-collapsed unique names), Expense voucher (immediate post, PO-04 numbering ExpenseVoucher=8, void with reason keeps number), ExpenseService (record/void/list/totals-by-category), TreasuryJournalService (journal + balance per payment method: receipts in, disbursements and expenses out). SchemaUpgrades.EnsureExpenseTablesAsync for existing SQLite DBs. Tests: ExpenseTests (4, incl. T-EXP-02a).
- BNK-02/03/04: Cheque entity (Pending/Collected/Bounced), ChequeService - record (no ledger/treasury effect, PO-05 pending line via GetPendingIncomingTotalAsync), CollectAsync (creates real receipt/disbursement voucher through PaymentService; debt and treasury move), BounceAsync (pending: clears line; collected: voids voucher first, debt restored), GetDueSoonAsync (BNK-03). SchemaUpgrades.EnsureChequeTablesAsync. Tests: ChequeTests (5, incl. T-BNK-02a/b, 03a, 04a, bounce-after-collect).
- Full suite: 223/223 (Domain 36, Infrastructure 72, Presentation.Core 73, Printing 42).

## Slice 13 (2026-11-27 ~02:28 EET) - urgent money fixes + reports backend
- ChequeService guards (test engineer's MoneyDocsExtraTests, 3 REAL BUGs): CollectAsync validates status BEFORE creating the voucher (double-collect / collect-bounced now refused with no stray voucher); BounceAsync validates status+reason BEFORE voiding the collection voucher. All 12 extra tests in tree, unskipped, green.
- ReportsService (RPT backend): GetPartyStatementAsync (statement + PO-05 pending cheques line), GetDailyTreasurySummaryAsync (per-method in/out/net for a day), GetSalesAndProfitAsync (RPT-01/06, T-RPT-06a: cost from the sale movement), GetStockValuationAsync (replay per product+warehouse), GetLowStockAsync (RPT-10/INV-09 via Product.MinStock; CatalogService.SetProductMinStockAsync added), GetTopItemsAsync (by sold qty). New repo reads: ISalesInvoiceRepository.ListPostedWithLinesAsync, IStockRepository.ListAllMovementsAsync.
- Full suite: 241/241 (Domain 36, Infrastructure 90, Presentation.Core 73, Printing 42).

## Slice 14 (2026-11-27 ~02:31 EET) - Build 1 acceptance gap sweep
- Gap analysis vs Rewaq_Build1_Acceptance_Tests (8970ce2f): closed T-PAY-01a+T-TRE-02a (receipt in statement + treasury), T-SAL-09c (received stored, change derived, identical after reopen), T-SAL-15a (quick sale on default cash customer shows in statement). Verified already-covered: T-SAL-02a/09a/09b/16a/17a/18a/19a/19b/20a/34a/41a(G63), T-MD-08a/08b, T-LED-01a, T-GEN-01a, T-SYS-08a/09a, G61, G62. WPF/printing lanes: T-PRN-04a/b, T-SAL-21a/22a/23a, T-MD-09a, T-SYS-13a.
- Full suite: 244/244.

## Slice 14b (2026-11-27 ~02:38 EET) - supervisor stop-the-line + report defects
- DEF-92: return cap now sums per SOURCE invoice line at posting (sales + purchase returns); two lines 5+5 on sold-6 refused, 5+1 passes, then nothing remains.
- DEF-93: voiding a cash-refund return is atomic with its refund voucher (one reason, one commit, audit-linked); blank reason refuses BEFORE touching the voucher.
- Report defects (ReportExtraTests, 9 tests in tree, 2 unskipped): GetSalesAndProfitAsync allocates the invoice-level discount pro rata across lines (revenue = what was charged); SalesProfitItemRow gained CostUnknown (unknown cost -> Profit 0, margin null, totals sum known-cost rows only); MarginPercent renamed to MarginFraction.
- Full suite: 253/253.

## Slice 15 (2026-11-27 ~02:41 EET) - SQL Server compatibility review
- SqlServerCompatTests (4): offline create-script generation on the SqlServer provider (model maps, Expenses/Cheques/returns tables present), money/quantity columns bigint (no float), filtered barcode unique index keeps its filter, nullable Number unique indexes get the automatic NOT NULL filter, PO-20 T-SQL trigger script well-formed.
- Verified by inspection: Arabic search fully in-memory (no collation dependence), returned-qty raw SQL ANSI-portable, SchemaUpgrades provider-gated, Posted=2 literal matches enum.
- Known gaps listed in report (SQLite-only AppHost wiring, no T-SQL SchemaUpgrades scripts, SQLite-only backup, no live Testcontainers run here, cosmetic collation ordering).
- Full suite: 257/257.

## Slice 15b (2026-11-27 ~02:43 EET) - DEF-95
- SalesProfitReport: TotalRevenue/TotalCost/GrossProfit now sum known-cost rows only (Revenue - Cost == Profit always); new UnknownCostRevenue field carries the rest. Def95Tests: one known + one unknown item.
- Full suite: 258/258.

## Slice 16b (2026-11-27 ~02:57 EET) - user-facing message cleanup
- Stripped internal code suffixes (RET-xx, SAL-xx, PO-xx, D-xx, T-xxx, PO-xx) from every thrown DomainException/ArgumentException message in Application services and Domain entities; codes stay in code comments only. No logic change.
- Full suite: 265/265.

## Slice 17 (v17) - DEF-103 / T-INV-14a catalog management + archived-item visibility
- CatalogService: atomic CreateProductAsync(name, code?, barcode?, oem, aliases, units with factors, minStock, salePrice) - validates everything first, one SaveChanges at the end; code auto-generated (P-NNNN) when null; OEM stored as a ProductAlias per DB design v0.4.
- FindProductsByNameAsync: exact match after ArabicNormalizer (hamza/ta-marbuta/tatweel/whitespace).
- UpdateProductAsync: fields + default-list base-unit price + full alias-set replace (new ICatalogRepository.DeleteAliasesAsync).
- ArchiveProductAsync/UnarchiveProductAsync: Deactivate/Activate. Archived hidden from search (existing IsActive filter) and refused at sales draft creation (new check in SalesInvoiceService.AddLineInternalAsync).
- PO archived-visibility: stock valuation keeps archived rows with on-hand > 0 (hides zero rows); low-stock hides archived; invoices/movements/statements/profit/top-items untouched (history kept).
- Tests: tests/Rewaq.Infrastructure.Tests/CatalogDef103Tests.cs - 8 tests (full payload, 2 forced-failure atomicity, normalized duplicate lookup, update round-trip, archive sales/search, history+valuation/low-stock visibility, zero-on-hand valuation hide).
- Full suite: 273/273 (Domain 36, Infrastructure 122, Presentation.Core 73, Printing 42).

## Slice 18 (v18) - robustness/security pass: startup guard, restore, disk-full, power loss
- Rewaq.Composition/DatabaseStartupGuard (new): InspectAsync(dbFile) -> Ready/NewDatabase/Corrupted/Locked with clear Arabic messages; read-only probes, corrupted file byte-for-byte untouched. AppHost.InitializeDatabaseAsync consults it and throws the Arabic message (the existing WPF catch shows ex.Message), so a bad DB never hits EF.
- BackupService: split out public BackupToFileAsync(dbFile, target); failures now delete the partial file and wrap in Arabic messages; IsDiskFull (public) maps ERROR_DISK_FULL/ENOSPC/SQLITE_FULL(+extended) to "مفيش مساحة كافية على القرص...".
- BackupService.RestoreAsync(dbFile, backupFile) (new): verifies the backup (integrity_check) first, raw-copies the current DB + -wal/-shm to rewaq-before-restore-<ts>.db (works even when the current DB is corrupted), restores into a temp file, verifies page count, then swaps. Current DB untouched on any failure. Returns the safety-copy path.
- AppHost: PRAGMA journal_mode=WAL after EnsureCreated (crash atomicity, live reads).
- Tests: StartupRobustnessTests + StartupGuardIntegrationTests (12): corrupted DB reported in Arabic + untouched, missing/empty = fresh start, healthy = ready, locked DB via real second process (python3 /usr/bin/python3 holding PRAGMA locking_mode=EXCLUSIVE) -> Locked; restore roundtrip with safety copy, garbage backup rejected + DB untouched, restore over corrupted DB works + corrupt bytes preserved; disk-full mapping test + /dev/full end-to-end (BackupFailure, Linux-gated); WAL on after init; power-loss mid-transaction (connection killed without commit) leaves no partial rows, integrity ok.
- Full suite: 285/285 (Domain 36, Infrastructure 134, Presentation.Core 73, Printing 42).

## Slice 19 (v19) - beyond Build 1: LED-03 aging, PAY-05 credit offset, INV-08 stock count
- Ranked gap list sent to parent with the v19 report; top 3 implemented.
- LED-03: ReportsService.GetDebtAgingAsync(asOf) - per-invoice outstanding (customers receivable, suppliers payable), buckets 0-30/31-60/61-90/+90, age basis per DEF-16 (due date when set, else invoice date; basis flagged per row). ReportsService ctor now takes IPurchaseInvoiceRepository (two test fixtures updated).
- PAY-05: PaymentService.GetUnallocatedCreditAsync(partyId, direction) + ApplyCreditAsync(partyId, invoiceKind, invoiceId) - oldest-first allocation of unallocated remainders onto an outstanding invoice, never over-allocates, no cash movement, returns applied amount.
- INV-08: StockCountSession/StockCountLine entities (Draft/Approved), StockCountService (CreateSessionAsync/SetCountAsync/ApproveAsync(adjustUncounted)); approval writes StockAdjustment movements (surplus without cost flagged CostUnknown per PO-10/T-INV-11b), records book qty per line (RPT-07 input), locks the session (T-INV-08a). Uncounted products untouched unless adjustUncounted (D-05).
- Fix found by the new tests: IPartyPaymentRepository.GetAllocatedTotalAsync never translated (join over Money.Piastres); rewritten to join entities and sum in memory. ListPostedAsync now Includes allocations (UnallocatedAmount needs them).
- Tests: BeyondBuild1Tests (7). Full suite: 292/292 (Domain 36, Infra 141, Presentation.Core 73, Printing 42).

## Slice 20 (v20) — beyond-Build-1 wave 2
- RPT-05 item movement report: ReportsService.GetItemMovementsAsync(productId, warehouseId = null, ct) → ItemMovementRow(Date, MovementType, SourceDocType, SourceDocId, WarehouseId, WarehouseName, BaseQuantity, UnitCost, CostUnknown, RunningOnHand), chronological with running on-hand.
- RPT-02 purchases by period: ReportsService.GetPurchasesAsync(from, to, ct) → PurchasesReport(GrandTotal, ByItem, BySupplier).
- TRE-04 misc income: IncomeVoucher entity + IncomeVoucherService.RecordAsync(date, categoryId, amount, paymentMethodId, notes, ct) / VoidAsync(id, reason, ct) / ListAsync; DocumentKind.IncomeVoucher=9; income rows in TreasuryJournalService ("سند إيراد") and DailyTreasuryRow gained IncomeIn (Net = In+Inc−Pay−Exp); bands reuse the ExpenseCategory list; PaymentMethod.IsCash (default true); CatalogService.CreatePaymentMethodAsync(name, isCash = true, ct); SchemaUpgrades.EnsureIncomeVoucherTablesAsync + PRAGMA user_version stamped by AppHost.
- DSH-01/04: DashboardService.GetAsync(topDebtors = 10, ct) → DashboardTiles(TodaySales, TodayReceipts, CashInDrawer, Incoming/Outgoing cheques due-this-week + overdue, LowStockCount, TopDebtors).
- DEF-105: BackupService.RestoreAsync verifies marker tables + PRAGMA user_version ≤ CurrentSchemaVersion (=1) before swapping; Arabic refusals; signature unchanged.
- Tests: 8 new (BeyondBuild1Part2Tests 6, StartupRobustnessTests DEF-105 ×2). Full suite: Domain 36, Infra 149, Presentation.Core 73, Printing 42 = 300/300 green.

## Slice 21 (v21) — settings fix + transfers
- Settings bugfix (WPF report): SettingsService setters now persist immediately via IUnitOfWork. New ctor SettingsService(ISettingsRepository, IUnitOfWork) for writes; the read-only ctor throws InvalidOperationException on a setter instead of silently staging. All call sites updated. Test: value set in one scope is visible from a fresh context; read-only setter throws.
- INV-07 warehouse transfer: StockTransfer + StockTransferLine entities, DocumentKind.StockTransfer=10, StockMovementType.TransferOut=8/TransferIn=9, WarehouseTransferService.TransferAsync(date, fromWarehouseId, toWarehouseId, IReadOnlyList<StockTransferLineInput>(ProductId, Quantity in base units), notes, ct) / GetWithLinesAsync / ListAsync. Writes paired movements at the source's running average; TransferIn enters the destination's cost basis (StockLedger). Refusals: tracking off, same warehouse, insufficient stock (with available qty), all before numbering (PO-04). Movement Date follows the ledger convention (posting instant), not the document date.
- TRE-03/BNK-01 money transfer: TreasuryTransfer entity, DocumentKind.TreasuryTransfer=11, TreasuryTransferService.TransferAsync(date, fromMethodId, toMethodId, amount, notes, ct) / ListAsync. Journal legs "تحويل صادر"/"تحويل وارد"; DailyTreasuryRow gained TransferIn/TransferOut (Net = Receipts+Income+TransferIn − Payments−Expenses−TransferOut). Balance sufficiency NOT enforced (decision: owner can record the transfer before the funding receipts, same as payments are never blocked).
- Tests: 7 new (BeyondBuild1Part3Tests). Full suite: Domain 36, Infra 156, Presentation.Core 73, Printing 42 = 307/307 green.

## Slice 22 (v22) — SAL-09b cash-customer guard + installments + batches + closing accounts
- Bugfix (WPF report): credit remainder on the walk-in cash customer was accepted because the gateway substitutes the cash customer id (SAL-15) and the null check never fired. PostAsync now refuses when the invoice customer is the cash customer (matched by CatalogService.CashCustomerName), message "اختار العميل الأول عشان الباقي يتسجل عليه". Test covers refusal + named customer still posting.
- PAY-04 installments: Installment entity, InstallmentService.SetScheduleAsync(invoiceId, IReadOnlyList<InstallmentInput>(DueDate, Amount)) / GetScheduleAsync. Sum must equal invoice total; replace allowed until fully paid. Coverage derives from invoice PaidAmount, earliest first. ReportsService.GetDueInstallmentsAsync(asOf) → DueInstallmentRow(InstallmentId, SalesInvoiceId, InvoiceNumber, CustomerId, CustomerName, InstallmentNo, DueDate, Amount, Outstanding, DaysOverdue) (RPT-12, T-PAY-04a).
- BAT-02: InventoryService.SuggestFefoAsync(productId, warehouseId, quantity, ct) → FefoAllocation(BatchId, BatchNo, ExpiryDate, Available, Suggested) earliest-expiry-first (T-BAT-02a). Sales posting refuses a picked batch whose own balance is short, Arabic message (T-BAT-02b).
- BAT-03/RPT-11: ReportsService.GetExpiringBatchesAsync(asOf, withinDays = 90, ct) → ExpiringBatchRow(BatchId, ProductId, ProductName, BatchNo, ExpiryDate, OnHand, DaysLeft, IsExpired), only batches with on-hand > 0, expired included (T-BAT-03a).
- RPT-09: ReportsService.GetIncomeStatementAsync(from, to) (revenue, sales returns, COGS from the movement ledger incl. return sign, expenses, other income, net) and GetBalanceSheetAsync(asOf) (cash+banks from journal legs, inventory valuation, customer receivables / supplier payables from ledger balances, pending incoming cheques, equity as balancing figure).
- IStockRepository gained ListBatchesAsync/GetBatchAsync; ReportsService ctor gained optional installmentRepo + salesReturns params; new Installments table via EnsureCreated + EnsureInstallmentTablesAsync (AppHost wired).
- Tests: 7 new (1 SAL-09b in CreditRemainderTests, 6 in BeyondBuild1Part4Tests). Full suite: Domain 36, Infra 163, Presentation.Core 73, Printing 42 = 314/314 green.

## Slice 23 (v23) — hardening: rounding, seeder batching, perf, concurrency, restore + real-mode empty-start fix
- Rounding drift (reviewer #5): new RoundingDriftTests (6) pin GEN-05/DIS-02 across discounts and returns - line % rounding, largest-remainder distribution exactness incl. a 500-case sweep, Times/Percent half-away-from-zero, RecalculateTotals idempotent. No core-math bug found. FINDING for PO: a linked full return mirrors line price + line discount (T-RET-02b) but never apportions the invoice HEADER discount, so returning a header-discounted invoice overcredits the customer by exactly the header discount (test documents current spec-conformant behavior; DIS-02 speaks of invoices only). Needs a PO decision, not a silent fix.
- Seeder batching (reviewer #22): RewaqDbSeeder product loop builds Product entity graphs in memory and saves once instead of per-item service calls.
- Performance test (PerformanceTests, cached dataset at /tmp/rewaq-perf): 2,000 products + 5,000 parties + 2,000 invoices x 10 lines (20k lines + 20k issue movements), one-time EF seed ~8 s. Measured: item search 122 ms, 10-line invoice post 200 ms, sales-and-profit report 925 ms, debt aging 583 ms, dashboard 509 ms. All far inside the desktop ceilings the test asserts (2 s / 5 s / 20 s / 10 s / 30 s); nothing pathological to fix.
- Concurrency test (HardeningTests): two simultaneous posts over the same stock and same document kind - one wins, the loser fails cleanly (unique Number index + single-writer SQLite); no partial state, no number gap beyond the refused post. Acceptable for a single-user desktop; no retry UX added.
- Restore-then-continue test: backup -> post -> restore -> post continues numbering with no gap/duplicate ("1", "2", restore, "2" again). Found + fixed a real bug: pooled SQLite connections kept serving the PRE-RESTORE file after a successful restore; BackupService.RestoreAsync now clears the connection pool for the database after the swap.
- Return-mirror fix in test wiring: PartyLedgerService in the test now receives the sales-returns repository so balances include posted returns.
- Tester defect (high): a fresh REAL AppHost database was pre-seeded with the demo dataset (~11 s per DB). Fixed: RewaqDbSeeder.SeedStarterAsync runs once per database (starter marker) and creates only نقدي, the four EXP-01 expense categories (إيجار، كهرباء، نقل، رواتب), the walk-in cash customer عميل نقدي, and the main warehouse when TrackInventory is on. AppHost.InitializeDatabaseAsync now seeds the demo dataset only in training mode or when the caller passes an explicit item-names file; a real DB ignores a shipped owner_items.txt. SeedTrialAsync reuses starter rows by name instead of duplicating them. New RealModeSeedTests (2): fresh real DB has 0 invoices / 0 products / only the cash customer + starter rows + no second-run duplication; training DB gets the demo set with starter rows reused. Infra suite runtime dropped ~110 s -> ~40 s.
- Tester's V20ExtraTests merged (14 methods / 20 cases): income vouchers, stock count, debt-aging buckets, credit offset, dashboard tiles. One adaptation: the fixture turns TrackInventory on via SettingsService.SetTrackInventoryAsync(true) because stock movements/counts only exist with tracking on (INV-01 default off, PO-07); assertions unchanged.
- Tests: 27 new (RoundingDrift 6, Hardening 3, Performance 2, RealModeSeed 2, V20Extra 14). Full suite: Domain 42, Infra 190, Presentation.Core 73, Printing 42 = 347/347 green.

## Slice 24 (v24) — returns apportion the header discount + void-chain guards
- PO decision (v24): linked sales returns now apportion the source invoice's HEADER discount to the returned quantity - the customer is never credited more than he paid. SalesReturnLine gained InvoiceDiscountShare (Money, persisted; SchemaUpgrades.EnsureReturnDiscountShareAsync ALTERs existing DBs, wired in AppHost). SalesReturn.RecalculateTotals: Total = Subtotal - sum(shares); Subtotal still mirrors line prices/line discounts (T-RET-02b updated). SalesReturnService.ApportionInvoiceDiscountAsync computes per source line from the same DIS-02 largest-remainder distribution and credits the increment of the cumulative rounded share round(D_l x returnedSoFar / lineQty) - partial returns sum exactly, a full return credits the invoice net. Computed at draft creation (best effort) and recomputed authoritatively at posting after the RET-06 cap check. Unlinked lines carry no share. Tests: ReturnDiscountApportionmentTests (partial 22-share, 4 partials summing to the 603 net, two return lines on one source line) + the HardeningTests full-return test updated to the new behavior (return 603, balance 0; was: credited 670, balance -67).
- Void-chain review of v17-v23 with guards + tests (VoidChainTests): (a) SalesInvoiceService.VoidAsync AND VoidInvoiceWithPaymentsAsync now refuse an invoice with POSTED sales returns - "لا يمكن إلغاء فاتورة عليها مرتجعات مرحلة. الغي المرتجعات الأول." (was: double stock reversal + customer overcredited); (b) PurchaseInvoiceService.VoidAsync same for posted purchase returns ("لا يمكن إلغاء فاتورة شراء عليها مرتجعات مرحلة. الغي المرتجعات الأول."); (c) PaymentService.VoidAsync refuses to void a return's cash-refund voucher directly - "السند ده رد نقدي لمرتجع بيع مرحل. الغي المرتجع وهو هيلغي السند معاه." (and the purchase-side twin) - the DEF-93 chain voids it with its return. New optional ctor params (salesReturns/purchaseReturns) keep existing constructions source-compatible; DI injects the registered repos.
- Reviewed and judged clean, no change: return void unwinds its own movements + refund voucher atomically (DEF-93); payment void reopens invoice payment state per allocation (tester V20Extra covered); due-installments read filters posted invoices only; warehouse/treasury transfers have no void by design; income/expense voids are leaf documents.
- Tests: 6 new (ReturnDiscountApportionment 3, VoidChain 3). Full suite: Domain 42, Infra 196, Presentation.Core 73, Printing 42 = 353/353 green.

## Slice 25 (v25) — purchase-return apportionment + 30-day shop scenario + report edge cases
- Purchase-return mirror of v24 (PO decision 04:37): PurchaseReturnLine gained InvoiceDiscountShare (Money, persisted; SchemaUpgrades.EnsureReturnDiscountShareAsync now ALTERs PurchaseReturnLines too). PurchaseReturn.RecalculateTotals: Total = Subtotal - sum(shares). PurchaseReturnService.ApportionInvoiceDiscountAsync is the exact sales-side mirror (same largest-remainder increments, computed at draft, authoritative at posting after the RET-06 cap). Tests: PurchaseReturnDiscountApportionmentTests (3): partial share 22 of 201, balance -402; four partials sum to the 603 net exactly, balance 0; full return debits 603.
- End-to-end scenario (ShopWeekScenarioTests, one [Fact], in-memory SQLite, services only): 30 scripted days mixing opening stock, cash and credit sales, header- and line-discounted sales, linked credit/cash-refund returns, purchases with header discount + other charges, allocated/unallocated payments both directions, ApplyCreditAsync, incoming cheques (collect, then collect + bounce), expenses, income vouchers, treasury and warehouse transfers, stock counts (surplus/exact/shortage), and voids of a sale, a paid sale (VoidInvoiceWithPaymentsAsync), a sales return, a payment, an expense and an income voucher. Then every derived number is asserted against an independent recomputation from the raw posted documents: stock valuation = StockLedger replay per product per warehouse and never negative along the way; party balances + statements = document sums; treasury balances = journal sums per method; dashboard tiles = their report sources (today sales/receipts, cash in drawer, top debtors from aging, pending-cheque tiles); income statement arithmetic + sources over the month; balance sheet arithmetic + sources at day 30; document numbers unique per kind. All tie out exactly - no defects found.
- Report edge-case review (ReportEdgeCaseTests, 5 facts): every report (sales-and-profit, purchases, debt aging, stock valuation, item movements, daily treasury, income statement, balance sheet, expiring batches, due installments, low stock, top items, party statement, dashboard) on (a) a database with only master data and (b) a completely empty database: no throw, all zeros/empty. One posted document: exactly one row where expected, totals match. Past-only and REVERSED (from > to) date ranges with documents present: empty, no throw. Credit sale due in 30 days: lands in aging with Outstanding but does not pollute any past-due bucket. No bugs found; three initial test-side fixes were wrong expectations about opening-stock cost, not product defects.
- Tests: 9 new (PurchaseReturnDiscountApportionment 3, ShopWeekScenario 1, ReportEdgeCase 5). Full suite: Domain 42, Infra 205, Presentation.Core 73, Printing 42 = 362/362 green.

## Slice 26 (v26) — versioned schema upgrades + report export + backup-encryption decision
- Reviewer #23 (schema upgrades): SchemaUpgrades is now an ordered, versioned ladder. SchemaUpgradeStep(Version, Name, Apply); Steps = v2 barcode unique index, v3 expenses, v4 cheques, v5 income vouchers, v6 stock counts (NEW step - the v1.4 schema has no StockCountSessions/StockCountLines and no step existed), v7 transfers, v8 PaymentMethod.IsCash (NEW step - v1.4 PaymentMethods has no IsCash column; existing rows land DEFAULT 1: pre-IsCash containers were all physical drawers, matching the app default), v9 installments, v10 return discount share. SchemaUpgrades.CurrentSchemaVersion = 10; BackupService.CurrentSchemaVersion aliases it (restore still refuses newer-version backups). UpgradeToCurrentAsync reads PRAGMA user_version, applies every step above it in order, and stamps the successful PREFIX: a step that returns false (e.g. legacy duplicate barcodes) never crashes startup, does not stop later steps, and is retried every start because the version stays below it. An unstamped (0) database is treated as the v1.4-era schema. AppHost.InitializeDatabaseAsync now calls the single runner instead of the hand-listed steps + PRAGMA line. GetUserVersionAsync exposed for diagnostics.
- Frozen-snapshot test (SchemaUpgradePathTests): Assets/schema-v1.4.sql is the v1.4 EF model's GenerateCreateScript output, frozen. Tests: (a) build a v1.4 DB, seed it with v1.4-shaped data (posted invoice + lines + movements, no IsCash column), upgrade: version reaches 10, all 9 missing tables + both InvoiceDiscountShare columns + IsCash exist, old party/product/invoice/movement data reads back through the CURRENT context unchanged, GetSalesAndProfitAsync sees the old invoice (revenue 2000, cost 300), document numbering continues from the old sequence, and a second run is a no-op; (b) a pre-index database carrying legacy duplicate barcodes: the barcode step refuses, the version holds at 1, later steps still apply (all new tables exist), and after cleaning the duplicates the next run finishes the ladder; (c) fresh EnsureCreated DB reaches version 10 through the ladder.
- RPT-EXP report export (reviewer ask): Rewaq.Application/Services/ReportExportService.cs on ClosedXML 0.105.0 (MIT license). ReportTable(Title, Columns, Rows) with typed columns (Text/Money/Quantity/Integer/Date/DateTime); ReportTableMappers.From(...) flattens every report DTO (sales-and-profit, purchases, debt aging, stock valuation, item movements, daily treasury, income statement, balance sheet, expiring batches, due installments, low stock, top items, party statement) with Arabic headers. ExportXlsx: RTL worksheet, bold Arabic headers, numbers as numeric cells with formats, autosized columns, sheet-name sanitizing. ExportCsv: UTF-8 with BOM, invariant numbers (money 0.00, quantity 0.###), quoting for comma/quote/newline. Round-trip tests (ReportExportTests): xlsx re-opened with ClosedXML asserts RightToLeft + Arabic headers + XLDataType.Number cells with the right values; csv asserts the EF BB BF BOM, Arabic headers, "20.00"-style formatting; empty report exports headers only.
- Reviewer #11 (password-protected backups): NOT implemented, documented here per the fallback. Backups are raw copies of the db + -wal/-shm files and RestoreAsync validates and swaps raw files; System.IO.Compression cannot encrypt, SharpZipLib is GPL-with-exception, and DotNetZip (Ms-PL) is unmaintained since 2018. Changing the format also means the safety-critical restore path must sniff encrypted-zip vs raw-legacy forever. If wanted later, the low-risk shape is an optional "export encrypted copy" alongside the plain backup (DotNetZip AES), never a format change. The physical security note stands: backups sit next to the database, readable by anyone with the machine - full-disk encryption or an encrypted store for the Backups folder covers this without code.
- Tests: 7 new (SchemaUpgradePath 3, ReportExport 4). Full suite: Domain 42, Infra 212, Presentation.Core 73, Printing 42 = 369/369 green.

## Slice 27 (v27) — input hardening at the service layer + build-state refresh
- New InputGuards (Application): every refusal is a DomainException with a clean Arabic message BEFORE any entity construction or save. Guards: RequireName (empty/whitespace/invisible-only — zero-width and bidi marks never count as content — and over-length), GuardNotes (2000), RequirePositivePounds/RequireNonNegativePounds (cap 1e12 pounds, sub-piastre refused), RequirePositiveUnits/RequireNonNegativeUnits (cap 1e9 units, sub-thousandth refused), RequirePercentWithin100, GuardInvoiceLine (qty/price/discount incl. discount > line), GuardHeaderDiscount.
- Wired into every public entry point that takes numbers or text: CatalogService (unit/category/warehouse/payment-method/party/product names + duplicate-name refusals for units/warehouses/methods, negative credit limit), PaymentService.CreateAsync, ChequeService.RecordAsync (+ number/bank text), ExpenseService/IncomeVoucherService.RecordAsync, TreasuryTransferService, SalesInvoiceService (draft + SAL-16 add-line share the guard), PurchaseInvoiceService (incl. OtherCharges), SalesReturnService/PurchaseReturnService (line qty + manual price), StockCountService.SetCountAsync, WarehouseTransferService, InstallmentService (positive amounts; sum-vs-total existed).
- Fallout fixed (18 fuzz failures): ArgumentException leaks from entity constructors on zero/negative amounts (payment, cheque, expense) now clean Arabic DomainExceptions; OverflowException on 1e18-pound invoice price now refused at the boundary; zero/negative/huge/sub-resolution line quantities refused at draft; line amount-discount > line refused; discount percent outside 0..100 refused (line and header); 10k-char names/notes refused (SQLite ignores EF HasMaxLength, so this was a cross-provider leak); duplicate unit/warehouse/payment-method names refused; two English messages Arabized. Expense-category AddCategoryAsync stays idempotent by design.
- Test adaptations: ExpenseTests.Refused_recording_consumes_no_number now expects DomainException (was ArgumentException); V20ExtraTests fixture reuses the starter-seeded نقدي method instead of creating a duplicate (the duplicate-name guard caught it).
- Fuzz sweep (FuzzInputTests, 30 cases): boundary values over all the entry points above, Arabic with RTL marks and zero-width chars accepted and round-tripped, double-post/double-void clean refusals, and no partial state after any refusal.
- BUILD-STATE.md refreshed: "Current state (v27)" section at the top (what exists, schema version 10, test counts, known limits); the slice log continues below.
- Tests: 30 new. Full suite: Domain 42, Infra 242, Presentation.Core 73, Printing 42 = 399/399 green.

## Slice 28 (v28) — freeze slice: perf re-check + hand-off list (docs only, no code change)
- Perf re-run after the v27 guards, same cached dataset (2,000 products / 5,000 parties / 2,000 invoices x 10 lines): search 127 ms, 10-line post 397 ms, sales-and-profit 899 ms, debt aging 381 ms, dashboard 419 ms - unchanged within run-to-run noise (previous runs: 412-485 ms post, 918-1272 ms sales-and-profit) and far inside the ceilings. The InputGuards checks are a handful of comparisons per service call, outside the hot loops.
- BUILD-STATE.md gained the hand-off section in "Current state": not-built features (serials, batch-aware returns, saved report shortcuts, installment voiding, transfer voids, bank-account entity, backup encryption), and where every decision is recorded (PO list in the DECISIONS document + inline PO-xx comments; build-time decisions in the slice log; boundary messages in InputGuards.cs).
- No production or test code changed; the v27 zip remains the code-current merge.

## Slice 29 (v29) — UX build phase 1: drafts lifecycle for sales AND purchases (A2, DEF-112)
- Backend for the drafts list + reopen + edit + delete flow, both invoice kinds. New on SalesInvoiceService and PurchaseInvoiceService, identical shapes:
  - `ListDraftsAsync()` → `IReadOnlyList<DraftInvoiceSummary>` (new DTO in Dtos.cs: Id, Date, CreatedAt, PartyId, PartyName, LineCount, Total), newest first, drafts only, party name resolved.
  - `GetDraftAsync(id)` → the full draft with lines for reopening; refuses a non-draft ("الفاتورة دي مش مسودة. المسودات بس هي اللي بتتفتح للتعديل.").
  - `UpdateDraftAsync(id, Create...Input)` → validates EVERY line (product/unit lookups, guards) before touching the draft, then replaces header (new draft-only `SetHeader` on both entities) and all lines wholesale and recomputes totals; same draft id, no copies; refuses posted/voided ("لا يمكن تعديل فاتورة مرحلة أو ملغاة. التعديل على المسودات فقط."); a failed update saves nothing.
  - `DeleteDraftAsync(id)` → hard delete, drafts only ("لا يمكن مسح فاتورة مرحلة. المستندات المرحلة بتتلغى فقط ومبتتمسحش." — GEN-02); lines cascade-deleted.
- Repos: `ListDraftsWithLinesAsync` (Status == Draft, Include lines, CreatedAt desc) + `Remove` on both invoice repos. Purchase service's inline create-line loop extracted into AddLineInternalAsync shared by create and update.
- Updated drafts post normally afterwards (numbering at post, PO-04 untouched).
- Tests: 11 new (DraftsLifecycleTests): update replaces header/lines/total (sales+purchase), refuse update/get/delete on posted (sales+purchase), invalid-line update saves nothing, list shows drafts only newest-first with party name and total (sales+purchase), delete removes invoice AND its lines, updated draft posts with one number.
- Full suite: Domain 42, Infra 253, Presentation.Core 73, Printing 42 = 410/410 green.

## Slice 30 (v30) — UX build phase 2: return-source invoice picker (D-UX-15, DEF-141) + rebase onto v1.32-wip2
- Rebased onto rewaq-solution-with-wpf-v1.32-wip2 (the WPF lane's current tree with my v29 merged); my tree had been v1.4-based. Verified every lane diff was exactly my own post-v29 edits before carrying them over; WPF/Composition/Presentation files all taken from v1.32-wip2. My BUILD-STATE.md kept (their tree carried the older copy).
- SalesReturnService + PurchaseReturnService, identical shapes:
  - `ListReturnableInvoicesAsync(customerId/supplierId = null, numberContains = null, take = 50)` → `IReadOnlyList<ReturnableInvoiceRow>` (new DTO: InvoiceId, Number, Date, PartyId, PartyName, Total, PaidAmount, LineCount): posted invoices only, newest first (Date, PostedAt, Number desc), optional party + number-substring filters, fully returned invoices excluded (every line's posted-returned base qty >= sold base qty).
  - `GetReturnableLinesAsync(invoiceId)` → `IReadOnlyList<ReturnableLineRow>` (new DTO: LineId, ProductId, ProductUnitId, ProductName, SoldQuantity, AlreadyReturnedBase, RemainingBase, RemainingInSoldUnit, UnitPrice [unit cost on the purchase side], DiscountKind, DiscountValue, LineTotal): lines with nothing left omitted; refuses a non-posted invoice ("المرتجع بيتعمل من فاتورة مرحلة بس.").
- Repos: `SearchPostedWithLinesAsync(partyId, numberContains, take)` on both invoice repos; `GetReturnedBaseQuantitiesAsync(sourceLineIds)` batch form on both return repos (one query per picker page instead of one per line).
- Non-stock refusal messages Arabized in both invoice services ("الفاتورة غير موجودة.", "الوحدة المختارة لا تنتمي للصنف.", "الدفع النقدي الكامل يتطلب اختيار وسيلة الدفع.", "سبب الإلغاء مطلوب.", "لا يمكن إلغاء فاتورة غير مرحلة."). The two stock-availability messages (insufficient stock T-INV-03a, warehouse-required-when-tracking) were Arabized then REVERTED same-hour under the negative-stock freeze - untouched, still English, pending Moataz's notes.
- Tests: 5 new (ReturnPickerTests): posted-only picker with details; number/customer/take filters; partial return keeps invoice listed with correct remaining (5 sold, 2 returned, 3 remaining, sold-unit conversion); full return excludes; draft refused; purchase mirror. Full suite on the rebased tree: Infra 258/258 green.

## Slice 31 (v31) — picker take fix + history lists, voucher list, stocktake line delete, party edit (on wip3)
- Tester bug fixed: ListReturnableInvoicesAsync (sales + purchase) applied take in SQL before dropping fully-returned invoices. Repo SearchPostedWithLinesAsync now takes (skip, take); the service pages until `take` surviving rows or the list is exhausted. Regression: V31ExtraTests.Picker_take_counts_surviving_rows_not_raw_sql_rows.
- ListInvoiceHistoryAsync(status?, party?, from?, to?, numberContains?, take=200) on SalesInvoiceService and PurchaseInvoiceService -> InvoiceHistoryRow (Id, Number, Date, PartyId, PartyName, Total, PaidAmount, Status); any status, newest first. Repos: SearchAsync.
- PaymentService.ListVouchersAsync(party?, direction?, from?, to?, numberContains?, take=200) -> VoucherRow (incl. allocated/unallocated and party/method names; names need the new optional `catalog` ctor arg, otherwise null). Repo: SearchPostedAsync. Existing PaymentService.CreateAsync / VoidAsync already cover F4/F5 posting and void.
- StockCountService.RemoveCountAsync(sessionId, productId) + StockCountSession.RemoveCount: draft only, Arabic refusals. Does not touch negative-stock logic.
- CatalogService.UpdatePartyAsync(id, name, type, phone, address, creditLimitPounds?, defaultPriceListId?): guards via InputGuards; the default cash customer's name is protected (SAL-15 finds it by name).
- Observation (not changed): the SAL-04 full-cash shortcut in SalesInvoiceService.PostAsync creates its receipt voucher WITHOUT a document number (PartyPayment.AssignNumber is only called in PaymentService.CreateAsync). Voucher lists show Number null for those.
- Tests: 5 new (V31ExtraTests). Infra suite 263/263 green on wip3 base.

## Slice 32 (v32) — PO-46 units 1..n + SAL-04 voucher numbers + rebase onto v1.32-wip6
- Rebased onto rewaq-solution-with-wpf-v1.32-wip6 (sales screen rebuilt; backend byte-identical to
  wip5 outside Presentation/Composition/Grid). All WPF/Composition files taken from wip6.
- Units 1..n (PO-46, conditions: barcode per unit, base-unit stock only, line snapshot, used units
  archived not deleted, migration acceptance):
  - Line snapshot: `UnitName` (string?) + `UnitConversionFactor` (Quantity?, thousandths via
    NullableQuantityConverter) on SalesInvoiceLine / PurchaseInvoiceLine / SalesReturnLine /
    PurchaseReturnLine, set in every create/update path of the 4 services; linked return lines
    inherit the source line's snapshot. Old rows (NULL snapshot) fall back to the live unit name.
  - `ProductUnit.IsArchived` + `SetConversionFactor` / `Archive` / `Unarchive`; `Product.RemoveUnit`.
  - Archived units refused at entry, sales: "الوحدة المختارة من 'X' مؤرشفة ولا تصلح للبيع."
    purchase: "الوحدة المختارة من 'X' مؤرشفة ولا تصلح للشراء." History/reporting unaffected.
  - CatalogService PO-46 CRUD for the units editor:
    `GetProductUnitsAsync(productId)` -> ProductUnitRow(ProductUnitId, UnitId, UnitName,
      ConversionFactor, Barcode, IsBase, IsArchived), base unit first then by factor.
    `AddProductUnitAsync(productId, unitId, conversionFactor, barcode?)` — barcode unique across
      units AND products: "الباركود ده مستخدم لوحدة تانية." / "الباركود ده مستخدم لصنف تاني."
    `UpdateProductUnitAsync(productId, productUnitId, conversionFactor, barcode)` — base factor
      stays 1 ("وحدة الأساس معاملها 1 دائما."), same barcode guards; old documents unaffected
      (they carry their own snapshot).
    `RemoveProductUnitAsync(productId, productUnitId)` -> Deleted | Archived — base refused
      ("وحدة الأساس لا تحذف ولا تتأرشف."); used unit => Archived (GEN-02); unused => hard delete
      with its price rows.
  - Repo: `FindProductUnitByBarcodeAsync`, `IsProductUnitUsedAsync` (4 line tables),
    `DeletePricesForProductUnitAsync`.
- Schema v11 (unit-snapshots-and-archive): ProductUnits.IsArchived; the 4 line tables get
  UnitName + UnitConversionFactor backfilled from ProductUnit/Unit joins; an orphan product (no
  unit row) gets its base unit as unit 1 (factor 1) with the product barcode carried onto it;
  product barcode copied onto unit 1 where missing. CurrentSchemaVersion = 11.
  REAL BUG fixed during testing: the orphan INSERT round-tripped Guids through Guid.Parse ->
  ToString (lowercase), but EF Core's SQLite Guid mapping stores TEXT uppercase - the inserted row
  would have broken its own FK and later EF equality lookups. Ids are now carried as raw strings.
- Voucher numbers on the SAL-04 full-cash shortcut (parent decision: those vouchers stay
  UNNUMBERED; the list shows the source instead): `VoucherRow.SourceDocumentNumber`
  (e.g. "من فاتورة 1042"); repo SearchPostedAsync Includes allocations; PaymentService resolves
  the invoice number per linked allocation.
- Tests: 5 new (UnitsLifecycleTests) — editor list ordering + base flag; add/update barcode
  guards incl. cross-product; base-unit protections; used-unit archive vs unused delete with
  price rows; archived unit refused at sales AND purchase entry; V14 migration acceptance test
  (product count unchanged, exactly one factor-1 unit per product, barcode carried, old invoice
  reopens with the same unit/price via snapshot). Full suite on wip6: Infra 268/268 green.

## Slice 33 (v33) — document time-of-day (schema v12) + fixed-amount discount answer
- Fixed-amount invoice discount already existed and needed no code: DiscountKind.Amount with
  InvoiceDiscountValue in pounds on CreateSalesInvoiceInput / CreatePurchaseInvoiceInput (and so
  on draft update too), guarded non-negative, converted to piastres once (half-away-from-zero),
  distributed largest-remainder (DIS-02).
- Time of day on documents (schema v12, "document-time-of-day"): TimeUtc TEXT NULL on
  SalesInvoices, PurchaseInvoices, PartyPayments; old rows backfill from CreatedAt (already UTC),
  so every pre-v12 row shows its created time. CurrentSchemaVersion = 12.
  - Entities: TimeOnly? TimeUtc on SalesInvoice / PurchaseInvoice / PartyPayment; SetHeader takes
    timeUtc (keeps the old value when null).
  - Storage is UTC; the UI works in local wall time. New Application.Services.DocumentTime:
    ToUtc(date, localTime, utcNow) (null -> now) and ToLocal(date, utcTime).
  - API for WPF: CreateSalesInvoiceInput / CreatePurchaseInvoiceInput gain `TimeOnly? Time = null`
    (local picked time; null = now). PaymentService.CreateAsync gains `TimeOnly? time = null`
    placed AFTER ct so existing callers compile unchanged. DraftInvoiceSummary, InvoiceHistoryRow
    and VoucherRow gain `TimeOnly? Time` (local, null on pre-v12 rows). GetDraftAsync returns the
    entity; WPF converts TimeUtc with DocumentTime.ToLocal(inv.Date, inv.TimeUtc).
  - The SAL-04 shortcut vouchers inherit the invoice's TimeUtc.
- Tests: 3 new (TimeOfDayTests): explicit time round-trips through draft list, draft update and
  history row; null time defaults to the clock's time; voucher time; v1.4 rows backfill from
  CreatedAt on upgrade to v12. Full suite on wip6: Infra 271/271, Domain 42/42 green.
