// EF1002/EF1003 (SQL built by interpolation) are suppressed for this file on purpose. Every
// interpolated value here is a compile-time constant or machine-made, never user text:
// table/column names come from string literals or string[] constants in this file, the
// PRAGMA user_version value is an int computed from the Steps list, orphan-unit ids are
// Guids read from our own rows, and the one nullable barcode is quote-escaped.
#pragma warning disable EF1002, EF1003
using Microsoft.EntityFrameworkCore;

namespace Alabed.Infrastructure.Persistence;

/// <summary>One ordered, idempotent schema upgrade. Version is the PRAGMA user_version a database reaches once the step has applied.</summary>
public sealed record SchemaUpgradeStep(int Version, string Name, Func<AlabedDbContext, CancellationToken, Task<bool>> Apply);

/// <summary>
/// Schema upgrades for databases created before a model change. EnsureCreated only applies
/// the current model to FRESH databases; these steps carry existing ones forward. Each
/// step must be idempotent and must never crash startup - a step that cannot apply reports
/// false and leaves the database working as it was.
/// </summary>
public static class SchemaUpgrades
{
    /// <summary>Schema version of this build (PRAGMA user_version). Bump only by adding a step.</summary>
    public const int CurrentSchemaVersion = 21;

    /// <summary>
    /// The ordered upgrade ladder. Version 1 is the frozen v1.4-era schema; every later version
    /// is one idempotent step. Adding a column/table to the model means appending a step here so
    /// existing databases reach the current schema; fresh databases get everything from
    /// EnsureCreated and the steps no-op.
    /// </summary>
    public static IReadOnlyList<SchemaUpgradeStep> Steps { get; } =
    [
        new(2, "product-barcode-unique-index", EnsureProductBarcodeUniqueIndexAsync),
        new(3, "expense-tables", EnsureExpenseTablesAsync),
        new(4, "cheque-tables", EnsureChequeTablesAsync),
        new(5, "income-voucher-tables", EnsureIncomeVoucherTablesAsync),
        new(6, "stock-count-tables", EnsureStockCountTablesAsync),
        new(7, "transfer-tables", EnsureTransferTablesAsync),
        new(8, "payment-method-iscash", EnsurePaymentMethodIsCashAsync),
        new(9, "installment-tables", EnsureInstallmentTablesAsync),
        new(10, "return-discount-share", EnsureReturnDiscountShareAsync),
        new(11, "unit-snapshots-and-archive", EnsureUnitSnapshotsAsync),
        new(12, "document-time-of-day", EnsureDocumentTimesAsync),
        new(13, "product-default-purchase-cost", EnsureProductPurchaseCostAsync),
        new(14, "invoice-updated-at", EnsureInvoiceUpdatedAtAsync),
        new(15, "stock-source-line", EnsureStockSourceLineAsync),
        new(16, "warehouse-is-main", EnsureWarehouseIsMainAsync),
        new(17, "business-dates", EnsureBusinessDatesAsync),
        new(18, "invoice-revisions", EnsureInvoiceRevisionsAsync),
        new(19, "transfer-line-batch", EnsureTransferLineBatchAsync),
        new(20, "transfer-void-state", EnsureTransferVoidStateAsync),
        new(21, "transfer-line-index-not-unique", EnsureTransferLineIndexNotUniqueAsync),
    ];

    /// <summary>
    /// Applies every step above the database's current PRAGMA user_version, in order. Steps are
    /// idempotent, so a fresh EnsureCreated database just walks the ladder. A step that cannot
    /// apply (returns false, e.g. legacy duplicate barcodes) never crashes startup: the version
    /// advances only across the successful prefix, so the failed step is retried on every start
    /// while the steps after it stay applied.
    /// </summary>
    public static async Task<int> UpgradeToCurrentAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return CurrentSchemaVersion; // SQL Server: applied through the Windows/Testcontainers script gate

        var current = await GetUserVersionAsync(context, ct);
        if (current >= 15)
        {
            await using var shape = context.Database.GetDbConnection().CreateCommand();
            shape.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE (name='SourceLineId' AND upper(type)='TEXT') OR (name='CostLayerId' AND upper(type)='TEXT') OR (name='CostAmount' AND upper(type)='INTEGER')";
            // Additive and idempotent: an unreleased schema15 database created before PO-60 gains the column.
            shape.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PurchaseReturns') WHERE name='ValuationVariance'";
            if (Convert.ToInt64(await shape.ExecuteScalarAsync(ct)) == 0)
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE PurchaseReturns ADD COLUMN ValuationVariance INTEGER NOT NULL DEFAULT 0", ct);
            shape.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE (name='SourceLineId' AND upper(type)='TEXT') OR (name='CostLayerId' AND upper(type)='TEXT') OR (name='CostAmount' AND upper(type)='INTEGER')";
            var shapeOk = Convert.ToInt64(await shape.ExecuteScalarAsync(ct)) == 3;
            shape.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PurchaseReturns') WHERE name='ValuationVariance' AND upper(type)='INTEGER'";
            shapeOk = shapeOk && Convert.ToInt64(await shape.ExecuteScalarAsync(ct)) == 1;
            if (!shapeOk)
                throw new InvalidOperationException("Schema15 is incomplete or incompatible: StockMovements requires SourceLineId TEXT, CostLayerId TEXT and CostAmount INTEGER. Database preserved; use a reviewed repair, never recreate it.");
        }
        // An unstamped database (0) is the v1.4-era schema; the ladder starts at version 2.
        var contiguous = Math.Max(current, 1);
        foreach (var step in Steps.Where(s => s.Version > current).OrderBy(s => s.Version))
        {
            if (await step.Apply(context, ct) && contiguous == step.Version - 1)
                contiguous = step.Version;
        }
        if (contiguous != current)
            await context.Database.ExecuteSqlRawAsync($"PRAGMA user_version={contiguous};", ct);
        return contiguous;
    }

    /// <summary>PRAGMA user_version of the database; 0 when nothing was ever stamped.</summary>
    public static async Task<int> GetUserVersionAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        await using var cmd = context.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        if (context.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
            await context.Database.OpenConnectionAsync(ct);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// Unique index on non-null Product.Barcode (POS scan must resolve to exactly one item).
    /// Fresh databases get it from the model; this creates it on existing ones. When legacy
    /// duplicate barcodes exist the index is skipped (returns false) instead of failing
    /// startup - the application-layer check still rejects new duplicates, and the
    /// duplicates can be cleaned up before the next attempt.
    /// </summary>
    public static async Task<bool> EnsureProductBarcodeUniqueIndexAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var hasDuplicates = await context.Products
            .Where(p => p.Barcode != null)
            .GroupBy(p => p.Barcode)
            .AnyAsync(g => g.Count() > 1, ct);

        if (hasDuplicates)
            return false;

        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_products_barcode ON Products(Barcode) WHERE Barcode IS NOT NULL", ct);
        return true;
    }

    /// <summary>
    /// Expense tables for databases created before EXP shipped. Fresh databases get them from
    /// EnsureCreated; this creates them on existing ones. Idempotent, SQLite only.
    /// </summary>
    public static async Task<bool> EnsureExpenseTablesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS ExpenseCategories (
                Id TEXT NOT NULL PRIMARY KEY,
                Name TEXT NOT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_expensecategories_name ON ExpenseCategories(Name)", ct);
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS Expenses (
                Id TEXT NOT NULL PRIMARY KEY,
                Number TEXT NULL,
                Date TEXT NOT NULL,
                CategoryId TEXT NOT NULL REFERENCES ExpenseCategories(Id),
                Amount INTEGER NOT NULL,
                PaymentMethodId TEXT NOT NULL REFERENCES PaymentMethods(Id),
                Notes TEXT NULL,
                Status INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                VoidedAt TEXT NULL,
                VoidReason TEXT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_expenses_number ON Expenses(Number)", ct);
        return true;
    }

    /// <summary>Cheques table for databases created before BNK shipped. Idempotent, SQLite only.</summary>
    public static async Task<bool> EnsureChequeTablesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true;

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS Cheques (
                Id TEXT NOT NULL PRIMARY KEY,
                Direction INTEGER NOT NULL,
                PartyId TEXT NOT NULL REFERENCES Parties(Id),
                ChequeNumber TEXT NOT NULL,
                BankName TEXT NOT NULL,
                DueDate TEXT NOT NULL,
                Amount INTEGER NOT NULL,
                Notes TEXT NULL,
                Status INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                CollectedAt TEXT NULL,
                CollectedMethodId TEXT NULL,
                CollectionPaymentId TEXT NULL,
                BouncedAt TEXT NULL,
                BounceReason TEXT NULL
            )
            """, ct);
        return true;
    }

    /// <summary>TRE-04 income vouchers + PaymentMethods.IsCash column, applied to existing trial databases.</summary>
    public static async Task<bool> EnsureIncomeVoucherTablesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS IncomeVouchers (
                Id TEXT NOT NULL PRIMARY KEY,
                Number TEXT NULL,
                Date TEXT NOT NULL,
                CategoryId TEXT NOT NULL REFERENCES ExpenseCategories(Id),
                Amount INTEGER NOT NULL,
                PaymentMethodId TEXT NOT NULL REFERENCES PaymentMethods(Id),
                Notes TEXT NULL,
                Status INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                VoidedAt TEXT NULL,
                VoidReason TEXT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_incomevouchers_number ON IncomeVouchers(Number)", ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE INDEX IF NOT EXISTS ix_incomevouchers_date ON IncomeVouchers(Date)", ct);

        var hasIsCash = false;
        await using (var cmd = context.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PaymentMethods') WHERE name = 'IsCash'";
            if (context.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
                await context.Database.OpenConnectionAsync(ct);
            hasIsCash = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }
        if (!hasIsCash)
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE PaymentMethods ADD COLUMN IsCash INTEGER NOT NULL DEFAULT 1", ct);
        return true;
    }


    /// <summary>v24: apportioned invoice header discount per sales-return line, added to existing databases.</summary>
    public static async Task<bool> EnsureReturnDiscountShareAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var hasColumn = false;
        await using (var cmd = context.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('SalesReturnLines') WHERE name = 'InvoiceDiscountShare'";
            if (context.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
                await context.Database.OpenConnectionAsync(ct);
            hasColumn = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }
        if (!hasColumn)
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE SalesReturnLines ADD COLUMN InvoiceDiscountShare INTEGER NOT NULL DEFAULT 0", ct);

        // v25: same apportionment mirrored to purchase-return lines.
        var hasPurchaseColumn = false;
        await using (var cmd = context.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PurchaseReturnLines') WHERE name = 'InvoiceDiscountShare'";
            if (context.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
                await context.Database.OpenConnectionAsync(ct);
            hasPurchaseColumn = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }
        if (!hasPurchaseColumn)
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE PurchaseReturnLines ADD COLUMN InvoiceDiscountShare INTEGER NOT NULL DEFAULT 0", ct);
        return true;
    }

    /// <summary>
    /// PO-46: unit snapshots (UnitName, UnitConversionFactor) on all four document line tables,
    /// backfilled from the linked ProductUnit/Unit so old invoices open and print exactly as before,
    /// and ProductUnits.IsArchived for archive-not-delete of used units.
    /// </summary>
    public static async Task<bool> EnsureUnitSnapshotsAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        async Task<bool> HasColumnAsync(string table, string column)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }

        if (!await HasColumnAsync("ProductUnits", "IsArchived"))
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE ProductUnits ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0", ct);

        // PO-46 migration: a product with no unit row gets its base unit as unit 1 (factor 1),
        // barcode carried - acceptance: after migration every product has exactly one unit.
        // Ids are carried as raw strings: EF Core's SQLite Guid mapping stores TEXT uppercase,
        // and a Guid.Parse -> ToString round-trip would lowercase them, breaking the FK match
        // against Products/Units and any later EF equality lookup.
        var orphans = new List<(string ProductId, string BaseUnitId, string? Barcode)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT p.Id, p.BaseUnitId, p.Barcode FROM Products p " +
                "WHERE NOT EXISTS (SELECT 1 FROM ProductUnits pu WHERE pu.ProductId = p.Id)";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                orphans.Add((reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
        foreach (var orphan in orphans)
        {
            var barcodeSql = orphan.Barcode is null ? "NULL" : "'" + orphan.Barcode.Replace("'", "''") + "'";
            var newId = Guid.NewGuid().ToString().ToUpperInvariant();
            await context.Database.ExecuteSqlRawAsync(
                $"INSERT INTO ProductUnits (Id, ProductId, UnitId, ConversionFactor, Barcode, IsArchived) " +
                $"VALUES ('{newId}', '{orphan.ProductId}', '{orphan.BaseUnitId}', 1000, {barcodeSql}, 0)", ct);
        }

        // PO-46 migration: the product-level barcode moves onto unit 1 (kept on Products too -
        // the unique index and old queries live there; the scan index prefers the unit barcode).
        await context.Database.ExecuteSqlRawAsync(
            "UPDATE ProductUnits SET Barcode = (SELECT p.Barcode FROM Products p WHERE p.Id = ProductUnits.ProductId) " +
            "WHERE Barcode IS NULL AND EXISTS (SELECT 1 FROM Products p WHERE p.Id = ProductUnits.ProductId " +
            "AND p.BaseUnitId = ProductUnits.UnitId AND p.Barcode IS NOT NULL)", ct);

        string[] lineTables = ["SalesInvoiceLines", "PurchaseInvoiceLines", "SalesReturnLines", "PurchaseReturnLines"];
        foreach (var table in lineTables)
        {
            if (!await HasColumnAsync(table, "UnitName"))
                await context.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD COLUMN UnitName TEXT NULL", ct);
            if (!await HasColumnAsync(table, "UnitConversionFactor"))
                await context.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD COLUMN UnitConversionFactor INTEGER NULL", ct);
            // PO-46 acceptance: an old invoice opens and prints with the same unit and price after migration.
            var sql = "UPDATE " + table + " SET " +
                "UnitName = (SELECT u.Name FROM Units u JOIN ProductUnits pu ON pu.UnitId = u.Id WHERE pu.Id = " + table + ".ProductUnitId), " +
                "UnitConversionFactor = (SELECT pu.ConversionFactor FROM ProductUnits pu WHERE pu.Id = " + table + ".ProductUnitId) " +
                "WHERE UnitName IS NULL";
            await context.Database.ExecuteSqlRawAsync(sql, ct);
        }
        return true;
    }

    /// <summary>
    /// Schema v12: documents carry a time of day with their date, stored as the PICKED WALL-CLOCK
    /// time ("HH:MM:SS" TEXT, no timezone conversion - tester decision: UTC round-trips are lossy
    /// across DST changes). Old rows keep working: TimeUtc backfills from the row's CreatedAt
    /// (UTC) converted once to local wall time, and the entity/DTOs tolerate NULL (shown as no
    /// time). Sales/purchase invoices cover drafts too; PartyPayments covers vouchers.
    /// </summary>
    public static async Task<bool> EnsureDocumentTimesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await context.Database.OpenConnectionAsync(ct);

        async Task<bool> HasColumnAsync(string table, string column)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }

        string[] tables = ["SalesInvoices", "PurchaseInvoices", "PartyPayments"];
        foreach (var table in tables)
        {
            if (!await HasColumnAsync(table, "TimeUtc"))
                await context.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD COLUMN TimeUtc TEXT NULL", ct);
            // Backfill old rows from the creation instant (stored UTC), converted ONCE to wall clock.
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE {table} SET TimeUtc = time(CreatedAt, 'localtime') WHERE TimeUtc IS NULL", ct);
        }
        return true;
    }

    /// <summary>Schema v13: optional per-product default/last purchase cost (piastres, base unit).</summary>
    public static async Task<bool> EnsureProductPurchaseCostAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await context.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Products') WHERE name = 'DefaultPurchaseCost'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE Products ADD COLUMN DefaultPurchaseCost INTEGER NULL", ct);
        return true;
    }

    /// <summary>
    /// Schema18: immutable revision rows for edited posted invoices. Additive table + unique (kind, document, revision) index +
    /// two triggers that refuse any UPDATE or DELETE. Nothing existing is touched or backfilled: revision 0 is derived, never stored.
    /// </summary>
    /// <summary>19 (10.1): StockTransferLines gains BatchId so a transfer carries the batch it moved, and the
    /// unique index widens to (transfer, product, batch). Additive and idempotent.</summary>
    public static async Task<bool> EnsureTransferLineBatchAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true) return true;
        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await context.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockTransferLines') WHERE name='BatchId'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
        {
            cmd.CommandText = "ALTER TABLE StockTransferLines ADD COLUMN BatchId TEXT NULL";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        cmd.CommandText = "DROP INDEX IF EXISTS IX_StockTransferLines_TransferId_ProductId";
        await cmd.ExecuteNonQueryAsync(ct);
        cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS IX_StockTransferLines_TransferId_ProductId_BatchId ON StockTransferLines (TransferId, ProductId, BatchId)";
        await cmd.ExecuteNonQueryAsync(ct);
        return true;
    }

    /// <summary>20 (10.2): StockTransfers gains IsVoided / VoidReason / VoidedAt so a posted transfer can be voided
    /// instead of corrected with a transfer back. Additive and idempotent.</summary>
    public static async Task<bool> EnsureTransferVoidStateAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true) return true;
        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await context.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        async Task<bool> HasColumnAsync(string column)
        {
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('StockTransfers') WHERE name='{column}'";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }
        if (!await HasColumnAsync("IsVoided"))
        {
            cmd.CommandText = "ALTER TABLE StockTransfers ADD COLUMN IsVoided INTEGER NOT NULL DEFAULT 0";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (!await HasColumnAsync("VoidReason"))
        {
            cmd.CommandText = "ALTER TABLE StockTransfers ADD COLUMN VoidReason TEXT NULL";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (!await HasColumnAsync("VoidedAt"))
        {
            cmd.CommandText = "ALTER TABLE StockTransfers ADD COLUMN VoidedAt TEXT NULL";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        return true;
    }

    /// <summary>21 (10.1 fix): a transfer may carry two lines of the same product and batch (the guard adds them
    /// up), so the (transfer, product, batch) index stops being unique. Idempotent.</summary>
    public static async Task<bool> EnsureTransferLineIndexNotUniqueAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true) return true;
        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await context.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DROP INDEX IF EXISTS IX_StockTransferLines_TransferId_ProductId_BatchId";
        await cmd.ExecuteNonQueryAsync(ct);
        cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_StockTransferLines_TransferId_ProductId_BatchId ON StockTransferLines (TransferId, ProductId, BatchId)";
        await cmd.ExecuteNonQueryAsync(ct);
        return true;
    }

    public static async Task<bool> EnsureInvoiceRevisionsAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: schema18-sqlserver-candidate.sql, not executed yet
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS InvoiceRevisions (
                Id TEXT NOT NULL PRIMARY KEY,
                DocumentKind INTEGER NOT NULL,
                DocumentId TEXT NOT NULL,
                RevisionNo INTEGER NOT NULL,
                AtUtc TEXT NOT NULL,
                ShopLocalTime TEXT NOT NULL,
                ShopZoneId TEXT NOT NULL,
                Reason TEXT NOT NULL,
                TotalAfterPiastres INTEGER NOT NULL,
                BeforeJson TEXT NOT NULL,
                AfterJson TEXT NOT NULL,
                StockEffectJson TEXT NOT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS IX_InvoiceRevisions_DocumentKind_DocumentId_RevisionNo ON InvoiceRevisions(DocumentKind, DocumentId, RevisionNo)", ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER IF NOT EXISTS trg_InvoiceRevisions_no_update BEFORE UPDATE ON InvoiceRevisions BEGIN SELECT RAISE(ABORT, 'revisions are immutable'); END", ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER IF NOT EXISTS trg_InvoiceRevisions_no_delete BEFORE DELETE ON InvoiceRevisions BEGIN SELECT RAISE(ABORT, 'revisions are immutable'); END", ct);
        return true;
    }

    /// <summary>PO67/72: additive business/event dates. Document-derived current source dates are accepted, not independently proven pre-edit history. Legacy event identity remains unknown.</summary>
    public static async Task<bool> EnsureBusinessDatesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true) return true; // SQL Server requires its separate execution gate.
        var conn=context.Database.GetDbConnection();
        if(conn.State!=System.Data.ConnectionState.Open) await context.Database.OpenConnectionAsync(ct);
        foreach(var table in new[]{"StockMovements","SalesInvoices","PurchaseInvoices","SalesReturns","PurchaseReturns"})
        {
            var column=table=="StockMovements"?"BusinessDate":"VoidBusinessDate";
            await using var cmd=conn.CreateCommand();
            cmd.CommandText=$"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'";
            if(Convert.ToInt64(await cmd.ExecuteScalarAsync(ct))==0)
                await context.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD COLUMN {column} TEXT NULL",ct);
        }
        await using(var marker=conn.CreateCommand())
        {
            marker.CommandText="SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name='IsCancellation'";
            if(Convert.ToInt64(await marker.ExecuteScalarAsync(ct))==0)
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements ADD COLUMN IsCancellation INTEGER NULL",ct);
        }
        // PO72: the current recorded source Date is accepted historical document truth for disposable legacy data.
        // This is document-derived, NOT independent proof of the pre-edit date. No UTC/zone invention.
        // Original movement kinds only; cancellation/edit opposite-direction rows remain NULL.
        foreach(var source in new[]{("SalesInvoices",1,"3"),("PurchaseInvoices",2,"1"),("SalesReturns",3,"4"),("PurchaseReturns",4,"5"),("StockCountSessions",6,"7"),("StockTransfers",10,"8,9")})
        {
            const string unedited=""; // PO72 accepts the last recorded document Date, including edited sources.
            await context.Database.ExecuteSqlRawAsync($"""
                UPDATE StockMovements AS m SET BusinessDate=(SELECT d.Date FROM {source.Item1} d WHERE d.Id=m.SourceDocId{unedited})
                WHERE m.BusinessDate IS NULL AND m.SourceDocType={source.Item2} AND m.MovementType IN ({source.Item3})
                AND EXISTS(SELECT 1 FROM {source.Item1} d WHERE d.Id=m.SourceDocId{unedited})
                """,ct);
        }
        return true;
    }

    public static async Task<bool> EnsureWarehouseIsMainAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true) return true; // SQL Server: Windows/Testcontainers script gate (not executed here)
        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await context.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Warehouses') WHERE name='IsMain'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Warehouses ADD COLUMN IsMain INTEGER NOT NULL DEFAULT 0", ct);
        await context.Database.ExecuteSqlRawAsync("""
            UPDATE Warehouses SET IsMain = 1
            WHERE (SELECT COUNT(*) FROM Warehouses) = 1 AND IsActive = 1 AND NOT EXISTS (SELECT 1 FROM Warehouses WHERE IsMain = 1)
            """, ct);
        await context.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS ux_warehouses_main ON Warehouses(IsMain) WHERE IsMain = 1", ct);
        return true;
    }

    public static async Task<bool> EnsureStockSourceLineAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true) return true;
        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await context.Database.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name='SourceLineId'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements ADD COLUMN SourceLineId TEXT NULL", ct);
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name='CostAmount'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements ADD COLUMN CostAmount INTEGER NULL", ct);
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name='CostLayerId'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE StockMovements ADD COLUMN CostLayerId TEXT NULL", ct);
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PurchaseReturns') WHERE name='ValuationVariance'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE PurchaseReturns ADD COLUMN ValuationVariance INTEGER NOT NULL DEFAULT 0", ct);
        // Backfill only a sole, quantity-identical original issue for a sole product/batch line.
        await context.Database.ExecuteSqlRawAsync("""
            UPDATE StockMovements AS m SET SourceLineId = (
                SELECT l.Id FROM SalesInvoiceLines l
                WHERE l.InvoiceId=m.SourceDocId AND l.ProductId=m.ProductId
                  AND l.BatchId IS m.BatchId AND l.BaseQuantity=-m.BaseQuantity
            ) WHERE m.SourceLineId IS NULL AND m.SourceDocType=1 AND m.MovementType=3
              AND NOT EXISTS(SELECT 1 FROM SalesReturns r WHERE r.SalesInvoiceId=m.SourceDocId)
              AND (SELECT COUNT(*) FROM SalesInvoiceLines l WHERE l.InvoiceId=m.SourceDocId
                   AND l.ProductId=m.ProductId AND l.BatchId IS m.BatchId)=1
              AND (SELECT COUNT(*) FROM StockMovements x WHERE x.SourceDocId=m.SourceDocId
                   AND x.SourceDocType=m.SourceDocType AND x.ProductId=m.ProductId
                   AND x.BatchId IS m.BatchId)=1
            """, ct);
        return true;
    }

    /// <summary>Schema v14: UpdatedAt (nullable) on sales and purchase invoices, the posted-edit stale token.</summary>
    public static async Task<bool> EnsureInvoiceUpdatedAtAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var conn = context.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await context.Database.OpenConnectionAsync(ct);
        // Table names are the two constants below, never user text.
#pragma warning disable EF1002
        foreach (var table in new[] { "SalesInvoices", "PurchaseInvoices" })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = 'UpdatedAt'";
            if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) == 0)
                await context.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD COLUMN UpdatedAt TEXT NULL", ct);
        }
#pragma warning restore EF1002
        return true;
    }

    /// <summary>INV-07 stock transfers + TRE-03 treasury transfers, applied to existing databases.</summary>
    public static async Task<bool> EnsureTransferTablesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS StockTransfers (
                Id TEXT NOT NULL PRIMARY KEY,
                Number TEXT NULL,
                Date TEXT NOT NULL,
                FromWarehouseId TEXT NOT NULL REFERENCES Warehouses(Id),
                ToWarehouseId TEXT NOT NULL REFERENCES Warehouses(Id),
                Notes TEXT NULL,
                CreatedAt TEXT NOT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_stocktransfers_number ON StockTransfers(Number)", ct);
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS StockTransferLines (
                Id TEXT NOT NULL PRIMARY KEY,
                TransferId TEXT NOT NULL REFERENCES StockTransfers(Id),
                LineNo INTEGER NOT NULL,
                ProductId TEXT NOT NULL REFERENCES Products(Id),
                BaseQuantity INTEGER NOT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_stocktransferlines_transfer_product ON StockTransferLines(TransferId, ProductId)", ct);
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS TreasuryTransfers (
                Id TEXT NOT NULL PRIMARY KEY,
                Number TEXT NULL,
                Date TEXT NOT NULL,
                FromMethodId TEXT NOT NULL REFERENCES PaymentMethods(Id),
                ToMethodId TEXT NOT NULL REFERENCES PaymentMethods(Id),
                Amount INTEGER NOT NULL,
                Notes TEXT NULL,
                CreatedAt TEXT NOT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_treasurytransfers_number ON TreasuryTransfers(Number)", ct);
        return true;
    }


    /// <summary>PAY-04 installments, applied to existing databases. Idempotent, SQLite only.</summary>
    public static async Task<bool> EnsureInstallmentTablesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS Installments (
                Id TEXT NOT NULL PRIMARY KEY,
                SalesInvoiceId TEXT NOT NULL REFERENCES SalesInvoices(Id),
                InstallmentNo INTEGER NOT NULL,
                DueDate TEXT NOT NULL,
                Amount INTEGER NOT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_installments_invoice_no ON Installments(SalesInvoiceId, InstallmentNo)", ct);
        return true;
    }

    /// <summary>INV-06 stock counts, applied to existing databases. Idempotent, SQLite only.</summary>
    public static async Task<bool> EnsureStockCountTablesAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS StockCountSessions (
                Id TEXT NOT NULL PRIMARY KEY,
                Number TEXT NULL,
                Date TEXT NOT NULL,
                WarehouseId TEXT NOT NULL REFERENCES Warehouses(Id),
                Status INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                ApprovedAt TEXT NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_stockcountsessions_number ON StockCountSessions(Number)", ct);
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS StockCountLines (
                Id TEXT NOT NULL PRIMARY KEY,
                SessionId TEXT NOT NULL REFERENCES StockCountSessions(Id),
                ProductId TEXT NOT NULL REFERENCES Products(Id),
                CountedQuantity INTEGER NOT NULL,
                BookQuantity INTEGER NULL
            )
            """, ct);
        await context.Database.ExecuteSqlRawAsync(
            "CREATE UNIQUE INDEX IF NOT EXISTS ux_stockcountlines_session_product ON StockCountLines(SessionId, ProductId)", ct);
        return true;
    }

    /// <summary>
    /// PaymentMethod.IsCash (cash drawer vs bank/e-wallet), added to existing databases. Existing
    /// rows predate the distinction: they were all physical containers, so the column lands with
    /// DEFAULT 1, matching the app default for a new method (CatalogService.CreatePaymentMethodAsync).
    /// Idempotent, SQLite only.
    /// </summary>
    public static async Task<bool> EnsurePaymentMethodIsCashAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return true; // SQL Server: applied through the Windows/Testcontainers script gate

        var hasColumn = false;
        await using (var cmd = context.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('PaymentMethods') WHERE name = 'IsCash'";
            if (context.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
                await context.Database.OpenConnectionAsync(ct);
            hasColumn = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
        }
        if (!hasColumn)
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE PaymentMethods ADD COLUMN IsCash INTEGER NOT NULL DEFAULT 1", ct);
        return true;
    }
}
