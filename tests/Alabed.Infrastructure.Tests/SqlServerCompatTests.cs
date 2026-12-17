using Microsoft.EntityFrameworkCore;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// SQL Server portability gate: the model must map cleanly on the SqlServer provider.
/// Offline check - builds the model and generates the create script without a server;
/// the live Testcontainers run stays the Windows-side gate.
/// </summary>
public class SqlServerCompatTests
{
    private static string GenerateScript()
    {
        var options = new DbContextOptionsBuilder<AlabedDbContext>()
            .UseSqlServer("Server=localhost;Database=alabed_compat;User Id=x;Password=y;TrustServerCertificate=True")
            .Options;
        using var context = new AlabedDbContext(options);
        return context.Database.GenerateCreateScript();
    }

    [Fact]
    public void Model_maps_and_generates_a_create_script_on_sqlserver()
    {
        var script = GenerateScript();

        script.ShouldContain("[Expenses]");
        script.ShouldContain("[ExpenseCategories]");
        script.ShouldContain("[Cheques]");
        script.ShouldContain("[StockMovements]");
        script.ShouldContain("[SalesReturns]");
    }

    [Fact]
    public void Money_and_quantity_columns_are_bigint_on_sqlserver()
    {
        var script = GenerateScript();

        // PO-26: piastres/thousandths are integer columns on both providers, never float/decimal
        script.ShouldNotContain("float");
        script.ShouldNotContain(" real");
        var amountLine = script.Split('\n').First(l => l.Contains("[Amount]"));
        amountLine.ShouldContain("bigint");
    }

    [Fact]
    public void Filtered_and_unique_indexes_carry_their_filters_on_sqlserver()
    {
        var script = GenerateScript();

        // barcode scan must resolve to exactly one item; nulls stay out of the unique index
        var barcodeIndex = script.Split('\n').First(l => l.Contains("ux_products_barcode"));
        barcodeIndex.ShouldContain("UNIQUE");
        script.ShouldContain("WHERE [Barcode] IS NOT NULL");

        // nullable document numbers (drafts) get an automatic NOT NULL filter on SQL Server
        script.ShouldContain("WHERE [Number] IS NOT NULL");
    }

    [Fact]
    public void Po20_guard_script_is_valid_tsql_shape_for_every_guarded_table()
    {
        var script = PostedDocumentGuards.SqlServerScript();

        script.ShouldContain("CREATE OR ALTER TRIGGER");
        script.ShouldContain("RAISERROR");
        script.ShouldContain("[trg_SalesInvoices_posted_guard]");
        script.ShouldContain("[trg_SalesReturns_posted_guard]");
        // one trigger per guarded table, none malformed (no template braces left)
        script.ShouldNotContain("{0}");
    }
}
