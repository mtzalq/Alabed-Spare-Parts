using Microsoft.EntityFrameworkCore;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Warehouses;
using Alabed.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Alabed.Infrastructure.Tests;

/// <summary>PO-65: explicit main warehouse. Invariant is zero or one main, never inferred.</summary>
public class MainWarehouseTests
{
    private static async Task<List<Warehouse>> All(AlabedDbContext c) => await c.Warehouses.AsNoTracking().OrderBy(w => w.Name).ToListAsync();

    [Fact]
    public async Task The_first_warehouse_is_main_and_later_ones_are_not()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);   // Env creates the first warehouse
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        var all = await All(e.Ctx);
        all.Count.ShouldBe(2);
        all.Single(w => w.Id == e.Warehouse).IsMain.ShouldBeTrue();
        all.Single(w => w.Id == second).IsMain.ShouldBeFalse();
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(e.Warehouse);
    }

    [Fact]
    public async Task Setting_a_new_main_clears_the_old_one_and_leaves_exactly_one()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        await e.Catalog.SetMainWarehouseAsync(second);
        e.Ctx.ChangeTracker.Clear();
        var all = await All(e.Ctx);
        all.Count(w => w.IsMain).ShouldBe(1);
        all.Single(w => w.IsMain).Id.ShouldBe(second);
        await e.Catalog.SetMainWarehouseAsync(second);           // idempotent
        (await All(e.Ctx)).Count(w => w.IsMain).ShouldBe(1);
    }

    [Fact]
    public async Task An_inactive_or_unknown_warehouse_cannot_become_main_and_the_current_main_stays()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        (await e.Ctx.Warehouses.SingleAsync(w => w.Id == second)).Deactivate();
        await e.Ctx.SaveChangesAsync();
        var ex = await Should.ThrowAsync<DomainException>(() => e.Catalog.SetMainWarehouseAsync(second));
        ex.Message.ShouldContain("موقوف");
        await Should.ThrowAsync<DomainException>(() => e.Catalog.SetMainWarehouseAsync(Guid.NewGuid()));
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(e.Warehouse);
        Should.Throw<InvalidOperationException>(() => (e.Ctx.Warehouses.Single(w => w.Id == e.Warehouse)).Deactivate());
    }

    [Fact]
    public async Task A_failed_main_switch_keeps_the_previous_main_in_the_database_and_in_memory()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        // failure injection: the write that would set the new main fails after the old main was already cleared in the same transaction
        await e.Ctx.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_set_main BEFORE UPDATE OF IsMain ON Warehouses WHEN NEW.IsMain = 1 BEGIN SELECT RAISE(ABORT, 'injected'); END");
        await Should.ThrowAsync<Exception>(() => e.Catalog.SetMainWarehouseAsync(second));
        (await Rows(e.Ctx)).Where(r => r.Main == 1).Select(r => r.Name).ShouldBe(["الرئيسي"], "the old main must survive a failed switch");
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(e.Warehouse);   // tracked entities reloaded too
        await e.Ctx.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_set_main");
        await e.Catalog.SetMainWarehouseAsync(second);                        // and the switch works once the fault is gone
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(second);
    }

    [Fact]
    public async Task A_sole_INACTIVE_warehouse_is_not_made_main_by_the_migration()
    {
        await using var e = await Schema15Async(1, 0);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE Warehouses SET IsActive = 0");
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await Rows(e.Ctx)).Single().Main.ShouldBe(0);
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBeNull();
    }

    /// <summary>Stale-read simulator: the first warehouse list the service asks for comes back empty while the other session's main row is committed.</summary>
    public class RaceProxy : System.Reflection.DispatchProxy
    {
        public ICatalogRepository Inner = null!; public AlabedDbContext Ctx = null!; public int Calls;
        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args)
        {
            if (m!.Name == nameof(ICatalogRepository.ListWarehousesAsync) && Calls++ == 1)   // call 0 is the duplicate-name check, call 1 is the "is this the first warehouse" read
            {
                Ctx.Database.ExecuteSqlRaw("INSERT INTO Warehouses (Id, Name, IsActive, IsMain) VALUES ('11111111-1111-1111-1111-111111111111', 'سبق', 1, 1)");
                return Task.FromResult<IReadOnlyList<Warehouse>>(new List<Warehouse>());
            }
            return m.Invoke(Inner, args);
        }
    }

    [Fact]
    public async Task Competing_first_warehouse_creation_fails_with_an_arabic_message_not_a_database_error_and_keeps_one_main()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await e.Ctx.Database.ExecuteSqlRawAsync("DELETE FROM Warehouses");
        e.Ctx.ChangeTracker.Clear();
        var proxy = System.Reflection.DispatchProxy.Create<ICatalogRepository, RaceProxy>();
        var rp = (RaceProxy)(object)proxy; rp.Inner = new CatalogRepository(e.Ctx); rp.Ctx = e.Ctx;
        var racing = new CatalogService(proxy, new UnitOfWork(e.Ctx));
        var ex = await Should.ThrowAsync<DomainException>(() => racing.CreateWarehouseAsync("أول"));
        ex.Message.ShouldContain("في نفس اللحظة");
        (await Rows(e.Ctx)).ShouldBe([("سبق", 1L)]);                              // exactly the winner's main, nothing half-written
        var retry = await e.Catalog.CreateWarehouseAsync("أول");                 // safe retry on the same context: not main
        (await Rows(e.Ctx)).Count(r => r.Main == 1).ShouldBe(1);
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldNotBe(retry);
    }

    [Fact]
    public async Task A_failed_switch_inside_a_caller_transaction_rolls_back_to_a_savepoint_and_leaves_no_partial_switch()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        await using var outer = await e.Ctx.Database.BeginTransactionAsync();
        await e.Ctx.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_set_main BEFORE UPDATE OF IsMain ON Warehouses WHEN NEW.IsMain = 1 BEGIN SELECT RAISE(ABORT, 'injected'); END");
        await Should.ThrowAsync<Exception>(() => e.Catalog.SetMainWarehouseAsync(second));
        await e.Ctx.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_set_main");
        // the caller catches the failure and carries on inside its own transaction: the old main must still be main right now
        (await Rows(e.Ctx)).Where(r => r.Main == 1).Select(r => r.Name).ShouldBe(["الرئيسي"]);
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(e.Warehouse);
        await outer.CommitAsync();
        (await Rows(e.Ctx)).Where(r => r.Main == 1).Select(r => r.Name).ShouldBe(["الرئيسي"]);
        // and a successful switch inside a caller transaction commits with it
        await using var outer2 = await e.Ctx.Database.BeginTransactionAsync();
        await e.Catalog.SetMainWarehouseAsync(second);
        await outer2.CommitAsync();
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(second);
    }

    [Fact]
    public async Task A_failed_or_successful_switch_never_flushes_or_loses_an_unrelated_pending_change()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        var party = await e.Catalog.CreatePartyAsync("P9", "عميل جديد", PartyType.Customer);
        e.Ctx.ChangeTracker.Clear();
        var p = await e.Ctx.Parties.SingleAsync(x => x.Id == party);
        p.Deactivate();                                            // caller's pending, unsaved change
        await e.Ctx.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_main BEFORE UPDATE OF IsMain ON Warehouses WHEN NEW.IsMain = 1 BEGIN SELECT RAISE(ABORT,'boom'); END");
        await Should.ThrowAsync<Exception>(() => e.Catalog.SetMainWarehouseAsync(second));
        e.Ctx.Entry(p).State.ShouldBe(EntityState.Modified, "the pending change is still pending, not lost and not saved");
        (await e.Ctx.Parties.AsNoTracking().SingleAsync(x => x.Id == party)).IsActive.ShouldBeTrue("not flushed by the failed switch");
        await e.Ctx.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_main");
        await e.Catalog.SetMainWarehouseAsync(second);
        e.Ctx.Entry(p).State.ShouldBe(EntityState.Modified);
        (await e.Ctx.Parties.AsNoTracking().SingleAsync(x => x.Id == party)).IsActive.ShouldBeTrue("not flushed by a successful switch either");
        await e.Ctx.SaveChangesAsync();                            // the caller can still save its own change afterwards
        (await e.Ctx.Parties.AsNoTracking().SingleAsync(x => x.Id == party)).IsActive.ShouldBeFalse();
    }

    [Fact]
    public async Task A_pending_rename_on_the_old_or_new_main_keeps_the_rename_and_the_main_flag_is_current_in_the_context()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        e.Ctx.ChangeTracker.Clear();
        var old = await e.Ctx.Warehouses.SingleAsync(w => w.Id == e.Warehouse);
        var target = await e.Ctx.Warehouses.SingleAsync(w => w.Id == second);
        old.Rename("اسم جديد"); target.Rename("فرع معدل");                 // both pending, unsaved
        await e.Catalog.SetMainWarehouseAsync(second);
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(second, "the context must not report the stale old main");
        old.IsMain.ShouldBeFalse(); target.IsMain.ShouldBeTrue();
        e.Ctx.Entry(old).State.ShouldBe(EntityState.Modified); e.Ctx.Entry(target).State.ShouldBe(EntityState.Modified);
        e.Ctx.Entry(old).Property(nameof(Warehouse.IsMain)).IsModified.ShouldBeFalse();
        await e.Ctx.SaveChangesAsync();                                      // saving the renames must not write a stale IsMain back
        e.Ctx.ChangeTracker.Clear();
        var rows = await e.Ctx.Warehouses.AsNoTracking().ToListAsync();
        rows.Count(w => w.IsMain).ShouldBe(1);
        rows.Single(w => w.Id == second).IsMain.ShouldBeTrue();
        rows.Single(w => w.Id == e.Warehouse).Name.ShouldBe("اسم جديد");
        rows.Single(w => w.Id == second).Name.ShouldBe("فرع معدل");
    }

    [Fact]
    public async Task A_failed_switch_with_pending_renames_keeps_the_old_main_flag_in_the_context_and_the_renames_pending()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        e.Ctx.ChangeTracker.Clear();
        var old = await e.Ctx.Warehouses.SingleAsync(w => w.Id == e.Warehouse);
        old.Rename("اسم جديد");
        await e.Ctx.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_main BEFORE UPDATE OF IsMain ON Warehouses WHEN NEW.IsMain = 1 BEGIN SELECT RAISE(ABORT,'boom'); END");
        await Should.ThrowAsync<Exception>(() => e.Catalog.SetMainWarehouseAsync(second));
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(e.Warehouse);
        old.IsMain.ShouldBeTrue();
        e.Ctx.Entry(old).State.ShouldBe(EntityState.Modified);
    }

    [Fact]
    public async Task The_database_itself_refuses_a_second_main()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var second = await e.Catalog.CreateWarehouseAsync("الفرع");
        await Should.ThrowAsync<Exception>(() => e.Ctx.Database.ExecuteSqlInterpolatedAsync($"UPDATE Warehouses SET IsMain = 1 WHERE Id = {second}"));
    }

    [Fact]
    public async Task A_database_with_no_main_never_gets_one_by_creating_another_warehouse()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        await e.Ctx.Database.ExecuteSqlRawAsync("UPDATE Warehouses SET IsMain = 0");
        e.Ctx.ChangeTracker.Clear();
        await e.Catalog.CreateWarehouseAsync("الفرع");
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBeNull("no inference: not alphabetical, not oldest, not newest");
    }

    [Fact]
    public async Task An_explicit_transfer_source_is_never_changed_by_the_main_setting()
    {
        await using var e = await SalesPostingTests.Env.CreateAsync(true);
        var branch = await e.Catalog.CreateWarehouseAsync("الفرع");
        var sup = await e.Catalog.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        await e.Purchase.PostAsync(await e.Purchase.CreateDraftAsync(new CreatePurchaseInvoiceInput(new DateOnly(2026, 11, 20), sup, null, branch, null, null,
            [new InvoiceLineInput(e.Product, e.ProductUnit, 10m, 5m)])));
        e.Ctx.ChangeTracker.Clear();
        var transfers = new WarehouseTransferService(new StockTransferRepository(e.Ctx), new StockRepository(e.Ctx), new CatalogRepository(e.Ctx),
            new SettingsRepository(e.Ctx), new DocumentSequenceRepository(e.Ctx), new UnitOfWork(e.Ctx), new FixedClock(DateTime.UtcNow));
        // main is e.Warehouse (empty); the user explicitly picks the non-main branch as source
        await transfers.TransferAsync(new DateOnly(2026, 11, 25), branch, e.Warehouse, [new StockTransferLineInput(e.Product, 4m)]);
        e.Ctx.ChangeTracker.Clear();
        var t = await e.Ctx.StockTransfers.SingleAsync();
        t.FromWarehouseId.ShouldBe(branch);
        t.ToWarehouseId.ShouldBe(e.Warehouse);
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(e.Warehouse);
    }

    // ---- migration from schema 15 (SQLite only; SQL Server NOT executed) ----
    private static async Task<SalesPostingTests.Env> Schema15Async(int warehouses, int mains)
    {
        var e = await SalesPostingTests.Env.CreateAsync(true);   // 1 warehouse (main)
        for (var i = 1; i < warehouses; i++) await e.Catalog.CreateWarehouseAsync("م" + i);
        if (warehouses == 0) await e.Ctx.Database.ExecuteSqlRawAsync("DELETE FROM Warehouses");
        await e.Ctx.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS ux_warehouses_main");
        await e.Ctx.Database.ExecuteSqlRawAsync("ALTER TABLE Warehouses DROP COLUMN IsMain");     // the real schema15 shape
        await e.Ctx.Database.ExecuteSqlRawAsync("PRAGMA user_version=15");
        e.Ctx.ChangeTracker.Clear();
        return e;
    }

    private static async Task<List<(string Name, long Main)>> Rows(AlabedDbContext c)
    {
        var list = new List<(string, long)>();
        var conn = c.Database.GetDbConnection();
        await using var cmd = conn.CreateCommand(); cmd.CommandText = "SELECT Name, IsMain FROM Warehouses ORDER BY Name";
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add((r.GetString(0), r.GetInt64(1)));
        return list;
    }

    [Fact]
    public async Task Upgrade_from_schema15_marks_a_sole_warehouse_main_and_is_idempotent()
    {
        await using var e = await Schema15Async(1, 0);
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await Rows(e.Ctx)).Single().Main.ShouldBe(1);
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        await e.Ctx.Database.ExecuteSqlRawAsync("PRAGMA user_version=15");
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);          // re-running the step changes nothing
        (await Rows(e.Ctx)).Single().Main.ShouldBe(1);
    }

    [Fact]
    public async Task Upgrade_from_schema15_leaves_two_or_more_warehouses_without_a_main_and_stays_that_way()
    {
        await using var e = await Schema15Async(3, 0);
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await Rows(e.Ctx)).Count.ShouldBe(3);
        (await Rows(e.Ctx)).Sum(r => r.Main).ShouldBe(0);
        await e.Ctx.Database.ExecuteSqlRawAsync("PRAGMA user_version=15");
        await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx);
        (await Rows(e.Ctx)).Sum(r => r.Main).ShouldBe(0);
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Upgrade_from_schema15_with_no_warehouses_changes_nothing_and_the_first_created_becomes_main()
    {
        await using var e = await Schema15Async(0, 0);
        (await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx)).ShouldBe(SchemaUpgrades.CurrentSchemaVersion);
        (await Rows(e.Ctx)).Count.ShouldBe(0);
        var id = await e.Catalog.CreateWarehouseAsync("جديد");
        (await e.Catalog.GetMainWarehouseIdAsync()).ShouldBe(id);
    }

    [Fact]
    public async Task Upgrade_keeps_the_unique_index_so_two_mains_stay_impossible()
    {
        await using var e = await Schema15Async(2, 0);
        await SchemaUpgrades.UpgradeToCurrentAsync(e.Ctx);
        await Should.ThrowAsync<Exception>(() => e.Ctx.Database.ExecuteSqlRawAsync("UPDATE Warehouses SET IsMain = 1"));
        (await Rows(e.Ctx)).Sum(r => r.Main).ShouldBe(0);
    }
}
