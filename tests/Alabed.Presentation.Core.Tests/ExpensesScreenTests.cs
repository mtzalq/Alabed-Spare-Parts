using Microsoft.Extensions.DependencyInjection;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Expenses;
using Shouldly;
using Xunit;

public class ExpensesScreenTests
{
    static readonly DateTime Today = new(2026, 11, 27);

    static async Task<(ExpensesViewModel Vm, Microsoft.Extensions.Hosting.IHost H, string F)> Real()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-exp-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        var vm = new ExpensesViewModel(h.Services.GetRequiredService<IExpensesGateway>(), () => Today);
        await vm.LoadAsync(); return (vm, h, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task Fresh_database_offers_starter_categories_and_a_cash_method()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Categories.Select(c => c.Name).ShouldBe(["إيجار", "كهرباء", "نقل", "رواتب"], ignoreOrder: true);
            vm.PaymentMethods.Select(m => m.Name).ShouldContain("نقدي");
            vm.DateText.ShouldBe("27/11/2026");
            // restarting does not duplicate the starter lists
            await AppHost.InitializeDatabaseAsync(h.Services); await vm.LoadAsync();
            vm.Categories.Count.ShouldBe(4); vm.PaymentMethods.Count.ShouldBe(1);
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Record_then_void_with_a_reason_keeps_the_voucher_on_the_list()   // T-EXP-02a, PO-21
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.AmountText = "300"; vm.Notes = "فاتورة الكهرباء";
            await vm.RecordAsync();
            vm.IsError.ShouldBeFalse(vm.Message); vm.Message.ShouldContain("300.00");
            vm.Rows.Count.ShouldBe(1); vm.Rows[0].Amount.Piastres.ShouldBe(30000); vm.TotalText.ShouldBe("300.00");
            vm.AmountText.ShouldBe("");

            vm.SelectedRow = vm.Rows[0];
            await vm.VoidAsync();                                   // no reason yet
            vm.IsError.ShouldBeTrue(); vm.Rows[0].IsVoided.ShouldBeFalse();
            vm.VoidReason = "اتسجل مرتين"; await vm.VoidAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            vm.Rows.Count.ShouldBe(0); vm.TotalText.ShouldBe("0.00");
            vm.ShowVoided = true; await vm.RefreshAsync();
            vm.Rows.Single().StatusText.ShouldContain("اتسجل مرتين");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Bad_amount_date_or_missing_pick_is_one_clear_message()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.AmountText = "0"; vm.DateText = "2026-11-27"; vm.SelectedCategory = null;
            await vm.RecordAsync();
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("بند"); vm.Message.ShouldContain("التاريخ"); vm.Message.ShouldContain("مبلغ");
            vm.Rows.Count.ShouldBe(0);
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task New_category_is_added_once_and_selected()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.NewCategoryName = "  صيانة   محل "; await vm.AddCategoryAsync();
            vm.SelectedCategory!.Name.ShouldBe("صيانة محل"); vm.Categories.Count.ShouldBe(5);
            vm.NewCategoryName = "صيانة محل"; await vm.AddCategoryAsync();
            vm.Categories.Count.ShouldBe(5);
            vm.NewCategoryName = " "; await vm.AddCategoryAsync(); vm.IsError.ShouldBeTrue();
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task This_month_is_the_default_view_and_all_months_widens_it()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.DateText = "15/10/2026"; vm.AmountText = "50"; await vm.RecordAsync();   // October
            vm.DateText = "05/11/2026"; vm.AmountText = "70"; await vm.RecordAsync();   // November
            vm.Rows.Select(r => r.Amount.Piastres).ShouldBe([7000]);
            vm.ShowAllMonths = true; await vm.RefreshAsync();
            vm.Rows.Count.ShouldBe(2); vm.TotalText.ShouldBe("120.00");
        }
        finally { Cleanup(h, f); }
    }
}
