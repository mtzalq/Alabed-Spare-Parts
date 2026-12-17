using Microsoft.EntityFrameworkCore;

namespace Alabed.Infrastructure.Persistence;

/// <summary>
/// PO-20 database guard, written for BOTH engines (DEF-49 clarification): after posting,
/// only Status/VoidedAt/VoidReason (void) and PaidAmount/PaymentStatus (payment engine) may
/// change. These two trigger scripts are the only provider-specific SQL allowed in v1
/// (PO-24 exception). The SQLite dialect is applied and tested in the sandbox; the T-SQL
/// dialect ships for the Windows/Testcontainers gate.
/// </summary>
public static class PostedDocumentGuards
{
    private const string SqliteTemplate = """
        CREATE TRIGGER IF NOT EXISTS trg_{0}_posted_guard
        BEFORE UPDATE ON {0}
        WHEN OLD.Status = 2 -- Posted
        BEGIN
            SELECT RAISE(ABORT, 'PO-20: posted document columns are immutable; void and repost instead')
            WHERE OLD.Number IS NOT NEW.Number
               OR OLD.Date IS NOT NEW.Date
               OR OLD.Subtotal IS NOT NEW.Subtotal
               OR OLD.DiscountKind IS NOT NEW.DiscountKind
               OR OLD.DiscountValue IS NOT NEW.DiscountValue
               OR OLD.DiscountAmount IS NOT NEW.DiscountAmount
               OR OLD.Total IS NOT NEW.Total
               OR OLD.Notes IS NOT NEW.Notes;
        END;
        """;

    private const string SqlServerTemplate = """
        CREATE OR ALTER TRIGGER [trg_{0}_posted_guard] ON [{0}]
        AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (
                SELECT 1 FROM inserted i JOIN deleted d ON i.Id = d.Id
                WHERE d.Status = 2
                  AND (ISNULL(i.Number, '') <> ISNULL(d.Number, '')
                    OR i.Date <> d.Date
                    OR i.Subtotal <> d.Subtotal
                    OR i.DiscountKind <> d.DiscountKind
                    OR i.DiscountValue <> d.DiscountValue
                    OR i.DiscountAmount <> d.DiscountAmount
                    OR i.Total <> d.Total
                    OR ISNULL(i.Notes, '') <> ISNULL(d.Notes, '')))
            BEGIN
                RAISERROR('PO-20: posted document columns are immutable; void and repost instead', 16, 1);
                ROLLBACK TRANSACTION;
            END
        END;
        """;

    private const string SqliteReturnTemplate = """
        CREATE TRIGGER IF NOT EXISTS trg_{0}_posted_guard
        BEFORE UPDATE ON {0}
        WHEN OLD.Status = 2 -- Posted
        BEGIN
            SELECT RAISE(ABORT, 'PO-20: posted document columns are immutable; void and repost instead')
            WHERE OLD.Number IS NOT NEW.Number
               OR OLD.Date IS NOT NEW.Date
               OR OLD.Subtotal IS NOT NEW.Subtotal
               OR OLD.Total IS NOT NEW.Total
               OR OLD.Reason IS NOT NEW.Reason
               OR OLD.Notes IS NOT NEW.Notes;
        END;
        """;

    private const string SqlServerReturnTemplate = """
        CREATE OR ALTER TRIGGER [trg_{0}_posted_guard] ON [{0}]
        AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (
                SELECT 1 FROM inserted i JOIN deleted d ON i.Id = d.Id
                WHERE d.Status = 2
                  AND (ISNULL(i.Number, '') <> ISNULL(d.Number, '')
                    OR i.Date <> d.Date
                    OR i.Subtotal <> d.Subtotal
                    OR i.Total <> d.Total
                    OR ISNULL(i.Reason, '') <> ISNULL(d.Reason, '')
                    OR ISNULL(i.Notes, '') <> ISNULL(d.Notes, '')))
            BEGIN
                RAISERROR('PO-20: posted document columns are immutable; void and repost instead', 16, 1);
                ROLLBACK TRANSACTION;
            END
        END;
        """;

    public static readonly string[] GuardedTables = ["SalesInvoices", "PurchaseInvoices"];

    /// <summary>Posted returns are immutable too (PO-20); their column set differs from invoices.</summary>
    public static readonly string[] GuardedReturnTables = ["SalesReturns", "PurchaseReturns"];

    public static string SqliteScript() =>
        string.Join('\n', GuardedTables.Select(t => string.Format(SqliteTemplate, t))
            .Concat(GuardedReturnTables.Select(t => string.Format(SqliteReturnTemplate, t))));

    public static string SqlServerScript() =>
        string.Join('\n', GuardedTables.Select(t => string.Format(SqlServerTemplate, t))
            .Concat(GuardedReturnTables.Select(t => string.Format(SqlServerReturnTemplate, t))));

    /// <summary>Applies the PO-20 guards on SQLite. Call after EnsureCreated (trial runtime and tests).</summary>
    public static async Task ApplySqliteAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        if (context.Database.ProviderName?.Contains("Sqlite") != true)
            return;

        foreach (var table in GuardedTables)
            await context.Database.ExecuteSqlRawAsync(string.Format(SqliteTemplate, table), ct);
        foreach (var table in GuardedReturnTables)
            await context.Database.ExecuteSqlRawAsync(string.Format(SqliteReturnTemplate, table), ct);
    }

    /// <summary>Drops the invoice guards inside the caller's transaction (posted-edit engine only).</summary>
    public static async Task SuspendInvoiceGuardsAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        var sqlite = context.Database.ProviderName?.Contains("Sqlite") == true;
        foreach (var table in GuardedTables)
        {
            var sql = sqlite
                ? $"DROP TRIGGER IF EXISTS trg_{table}_posted_guard"
                : $"DISABLE TRIGGER [trg_{table}_posted_guard] ON [{table}]";
            await context.Database.ExecuteSqlRawAsync(sql, ct);
        }
    }

    /// <summary>Puts the invoice guards back (same transaction, before commit).</summary>
    public static async Task RestoreInvoiceGuardsAsync(AlabedDbContext context, CancellationToken ct = default)
    {
        var sqlite = context.Database.ProviderName?.Contains("Sqlite") == true;
        foreach (var table in GuardedTables)
        {
            var sql = sqlite
                ? string.Format(SqliteTemplate, table)
                : $"ENABLE TRIGGER [trg_{table}_posted_guard] ON [{table}]";
            await context.Database.ExecuteSqlRawAsync(sql, ct);
        }
    }
}
