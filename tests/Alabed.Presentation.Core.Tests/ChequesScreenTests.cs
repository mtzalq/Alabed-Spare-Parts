using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Cheques;
using Shouldly;
using Xunit;

public class ChequesScreenTests
{
    static string D(int plusDays) => DateOnly.FromDateTime(DateTime.Now).AddDays(plusDays).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);

    static async Task<(ChequesViewModel Vm, Microsoft.Extensions.Hosting.IHost H, string F, Guid Cust)> Real()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-chq-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        Guid cust;
        using (var s = h.Services.CreateScope())
        {
            var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
            cust = await cat.CreatePartyAsync("C-900", "أحمد التوك توك", PartyType.Customer);
            await cat.AddPartyOpeningBalanceAsync(cust, 1000m, BalanceSide.Debit, DateOnly.FromDateTime(DateTime.Now));
        }
        var vm = new ChequesViewModel(h.Services.GetRequiredService<IChequesGateway>());
        await vm.LoadAsync();
        vm.SelectedParty = vm.Parties.First(p => p.Name == "أحمد التوك توك");
        return (vm, h, f, cust);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    static async Task<long> Bal(Microsoft.Extensions.Hosting.IHost h, Guid id)
    { using var s = h.Services.CreateScope(); return (await s.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(id)).Piastres; }
    static async Task Fill(ChequesViewModel vm, string num, string due, string amt)
    { vm.NumberText = num; vm.Bank = "بنك مصر"; vm.DueDateText = due; vm.AmountText = amt; await vm.RecordAsync(); }

    [Fact] public async Task Record_incoming_keeps_the_balance_then_collect_lowers_it_and_bounce_restores_it()
    {
        var (vm, h, f, cust) = await Real();
        try
        {
            vm.Parties.Select(p => p.Name).ShouldNotContain("عميل نقدي");
            await Fill(vm, "1001", D(10), "400");
            vm.IsError.ShouldBeFalse(vm.Message);
            vm.Rows.Count.ShouldBe(1); vm.PendingTotalText.ShouldContain("400");
            (await Bal(h, cust)).ShouldBe(100000);
            vm.SelectedRow = vm.Rows[0]; await vm.CollectAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            (await Bal(h, cust)).ShouldBe(60000);
            vm.SelectedRow = vm.Rows[0]; vm.BounceReason = "رصيد غير كاف"; await vm.BounceAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            (await Bal(h, cust)).ShouldBe(100000);
            vm.Rows[0].StatusText.ShouldContain("رصيد غير كاف");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Due_soon_toggle_shows_only_pending_cheques_due_within_seven_days_or_overdue()
    {
        var (vm, h, f, _) = await Real();
        try
        {
            await Fill(vm, "1", D(3), "100"); await Fill(vm, "2", D(30), "100"); await Fill(vm, "3", D(-2), "100");
            vm.Rows.Count.ShouldBe(3);
            vm.DueSoonText.ShouldContain("2");
            vm.DueSoonOnly = true; await vm.RefreshAsync();
            vm.Rows.Select(r => r.Number).ShouldBe(["1", "3"], ignoreOrder: true);
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Bad_input_gets_plain_arabic_messages_and_nothing_is_saved()
    {
        var (vm, h, f, _) = await Real();
        try
        {
            await Fill(vm, "", "99/99/2026", "0");
            vm.IsError.ShouldBeTrue();
            vm.Message.ShouldContain("رقم الشيك"); vm.Message.ShouldContain("يوم/شهر/سنة"); vm.Message.ShouldContain("أكبر من صفر");
            vm.Rows.Count.ShouldBe(0);
            await vm.CollectAsync(); vm.Message.ShouldContain("اختار الشيك");
            await Fill(vm, "5", D(1), "50"); vm.SelectedRow = vm.Rows[0]; vm.BounceReason = ""; await vm.BounceAsync();
            vm.Message.ShouldContain("سبب الارتداد");
        }
        finally { Cleanup(h, f); }
    }
}
