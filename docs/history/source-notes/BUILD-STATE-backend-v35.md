# BUILD-STATE backend v35 (2026-11-30)
Cumulative lane files vs wip10 (includes v34, v34b-e). Infra 291/291, Domain 42/42, full solution builds.

## Owner notes B (2026-11-30, relayed by the main agent; not verified by me against the owner's channel)
- No negative stock anywhere. StockGuard (Application) is the single rule: sale post, warehouse transfer,
  purchase void, purchase return post, sales-return void. Two lines of one product are summed. Refusals are
  checked before any number is taken or any state changes.
- AllowNegativeStock removed (getter false, SetAllowNegativeStockAsync(true) throws "البيع بالسالب اتلغى.").
  TrackInventory always true (setter no-op). PostingWarning.NegativeStockAllowed is never produced.
- A draft/return with no warehouse posts into the first warehouse; none exists -> "مفيش مخزن. اعمل مخزن الأول.".
- Old negative rows: NegativeStockService.GetNegativeBalancesAsync() lists, ZeroNegativeBalancesAsync() adds
  one NegativeBalanceCorrection movement per row (+deficit, cost 0) and one audit row. Button only. No migration.
- Schema v14: UpdatedAt on SalesInvoices and PurchaseInvoices (posted-edit stale token, feature still paused).
- SchemaUpgrades.cs: EF1002/EF1003 suppressed file-wide with a justification (all interpolated values are constants/ids).
- Tests: stock-less tests now seed stock through TestStock.SeedAsync; removed obsolete tests (transfer needs tracking).
- Attribution: the local-now default is a main-agent default, not an owner quote.
