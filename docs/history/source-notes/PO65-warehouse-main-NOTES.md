# PO-65 (2): warehouse IsMain, isolated patch on top of final3 (NOT merged into the schema15 line)
- Warehouse.IsMain; MarkMain (active only), ClearMain; Deactivate refuses the main.
- CatalogService: CreateWarehouseAsync marks main only when no warehouse exists; GetMainWarehouseIdAsync(); SetMainWarehouseAsync(id) (active only) -> ICatalogRepository.SetMainWarehouseAsync, ONE transaction: clear old, set new, commit; any failure rolls back and reloads tracked rows, so the previous main is kept.
- Invariant: zero or one main. Enforced by filtered unique index ux_warehouses_main (IsMain=1) on SQLite.
- Schema step 16 "warehouse-is-main": adds column, marks a SOLE warehouse main, 2+ stay without main, creates the index. Idempotent. CurrentSchemaVersion 15 -> 16.
- Seeder starter warehouse is main.
- SQL Server: NOT executed. Needed DDL: ALTER TABLE Warehouses ADD IsMain bit NOT NULL CONSTRAINT DF_Warehouses_IsMain DEFAULT 0; UPDATE Warehouses SET IsMain=1 WHERE (SELECT COUNT(*) FROM Warehouses)=1 AND IsActive=1 AND NOT EXISTS(SELECT 1 FROM Warehouses WHERE IsMain=1); CREATE UNIQUE INDEX ux_warehouses_main ON Warehouses(IsMain) WHERE IsMain = 1.
- Version pins that go red because 15 became 16 (tester-owned, not edited): Schema15ConservationUpgradeTests (CurrentSchemaVersion ShouldBe 15 and V14_pool_with_legacy_drift...), PostedEditSalesTests.Schema14_upgrade_adds_nullable_cost_columns... (UpgradeToCurrent ShouldBe 15).
- Tests: MainWarehouseTests (17), WarehouseIdentityRefusalTests (5). PO-66: no document uses the first warehouse any more; four service fallbacks refuse with Arabic guidance.
