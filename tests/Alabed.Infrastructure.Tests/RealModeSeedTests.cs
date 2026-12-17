using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>
/// Tester defect: a fresh REAL (non-training) AppHost database must start empty - only the
/// starter rows (نقدي, the four EXP-01 expense categories, the walk-in cash customer, main
/// warehouse when tracking is on). Demo data belongs to training mode only.
/// </summary>
public class RealModeSeedTests
{
    [Fact]
    public async Task Fresh_real_database_has_starter_rows_only_no_demo_data()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-real-{Guid.NewGuid():N}.db");
        try
        {
            // sample-items.txt sits next to the test assembly on purpose: before the fix this
            // made every real DB grow the demo dataset. Real mode must ignore it now.
            using (var host = AppHost.Build(file, training: false))
            {
                await AppHost.InitializeDatabaseAsync(host.Services);
                using var scope = host.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AlabedDbContext>();

                (await db.SalesInvoices.CountAsync()).ShouldBe(0);
                (await db.PurchaseInvoices.CountAsync()).ShouldBe(0);
                (await db.Products.CountAsync()).ShouldBe(0);
                (await db.StockMovements.CountAsync()).ShouldBe(0);

                // Parties: the walk-in cash customer and nothing else.
                var parties = await db.Parties.Select(p => new { p.Name, p.Type }).ToListAsync();
                parties.Count.ShouldBe(1);
                parties[0].Name.ShouldBe(CatalogService.CashCustomerName);

                // Starter rows: نقدي payment method + the four EXP-01 expense categories.
                (await db.PaymentMethods.Select(m => m.Name).ToListAsync()).ShouldBe(new[] { "نقدي" });
                (await db.ExpenseCategories.Select(c => c.Name).OrderBy(n => n).ToListAsync())
                    .ShouldBe(new[] { "إيجار", "رواتب", "نقل", "كهرباء" }.OrderBy(n => n).ToArray());

                // Tracking defaults off, so no warehouse yet.
                (await db.Warehouses.CountAsync()).ShouldBe(0);
            }

            // Starter seeding runs once: a second launch must not duplicate anything.
            using (var again = AppHost.Build(file, training: false))
            {
                await AppHost.InitializeDatabaseAsync(again.Services);
                using var scope = again.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AlabedDbContext>();
                (await db.Parties.CountAsync()).ShouldBe(1);
                (await db.PaymentMethods.CountAsync()).ShouldBe(1);
                (await db.ExpenseCategories.CountAsync()).ShouldBe(4);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { file, file + "-wal", file + "-shm" })
                if (File.Exists(x)) File.Delete(x);
        }
    }

    [Fact]
    public async Task Training_database_gets_the_demo_dataset_and_reuses_starter_rows()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-train-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file, training: true);
            await AppHost.InitializeDatabaseAsync(host.Services);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AlabedDbContext>();

            (await db.Products.CountAsync()).ShouldBeGreaterThan(0);
            (await db.Set<SalesInvoice>().CountAsync()).ShouldBeGreaterThan(0);
            // Starter rows were reused, not duplicated: one نقدي, one cash customer.
            (await db.PaymentMethods.CountAsync(m => m.Name == "نقدي")).ShouldBe(1);
            (await db.Parties.CountAsync(p => p.Type == PartyType.Customer && p.Name == CatalogService.CashCustomerName)).ShouldBe(1);
            (await db.ExpenseCategories.CountAsync()).ShouldBe(4);
            (await db.Warehouses.CountAsync()).ShouldBeGreaterThan(0);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var x in new[] { file, file + "-wal", file + "-shm" })
                if (File.Exists(x)) File.Delete(x);
        }
    }
}
