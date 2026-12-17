using Alabed.Application; using Alabed.Application.Abstractions; using Alabed.Domain.Entities.Payments;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Cheques;
using Alabed.Presentation.Core.Reports;
using Shouldly;
using Xunit;

public class ReportsScreenTests
{
    static async Task<(ReportsViewModel Vm, Microsoft.Extensions.Hosting.IHost H, string F)> Real()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-rpt-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        using (var s = h.Services.CreateScope())
        {
            var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
            var c = await cat.CreatePartyAsync("C-901", "أحمد التوك توك", PartyType.Customer);
            await cat.AddPartyOpeningBalanceAsync(c, 1000m, BalanceSide.Debit, DateOnly.FromDateTime(DateTime.Now));
            await s.ServiceProvider.GetRequiredService<ChequeService>().RecordAsync(ChequeDirection.Incoming, c, "77", "بنك مصر", DateOnly.FromDateTime(DateTime.Now).AddDays(5), 250m, null);
        }
        var vm = new ReportsViewModel(h.Services.GetRequiredService<IReportsGateway>());
        await vm.LoadAsync(); return (vm, h, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task Party_statement_shows_balance_and_the_pending_cheques_line()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.FromText.ShouldNotBeEmpty();
            vm.SelectedParty = vm.Parties.First(p => p.Name == "أحمد التوك توك");
            await vm.RunAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            vm.Table!.Summary.ShouldContain(s => s.StartsWith("الرصيد النهائي") && s.Replace(",", "").Contains("1000"));
            vm.Table.Summary.ShouldContain(s => s.StartsWith("شيكات تحت التحصيل") && s.Contains("250"));
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Every_report_runs_on_a_fresh_database_and_bad_dates_are_refused()
    {
        var (vm, h, f) = await Real();
        try
        {
            foreach (var k in ReportsViewModel.Kinds)
            {
                vm.SelectedKind = k; await vm.RunAsync();
                vm.IsError.ShouldBeFalse($"{k.Label}: {vm.Message}"); vm.Table.ShouldNotBeNull();
            }
            vm.SelectedKind = ReportsViewModel.Kinds[2]; vm.FromText = "x"; await vm.RunAsync();
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("يوم/شهر/سنة");
            vm.FromText = "10/11/2026"; vm.ToText = "01/11/2026"; await vm.RunAsync();
            vm.Message.ShouldContain("بعد تاريخ البداية");
        }
        finally { Cleanup(h, f); }
    }
}

public class DebtAgingScreenTests
{
    [Fact] public async Task Aging_report_lists_open_customer_invoices_with_buckets_and_the_basis_and_keeps_suppliers_apart()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-age-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider;
                var cat = sp.GetRequiredService<CatalogService>(); var repo = sp.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>();
                var wh = (await repo.ListWarehousesAsync()).FirstOrDefault()?.Id ?? await cat.CreateWarehouseAsync("الرئيسي");
                var unit = await cat.CreateUnitAsync("قطعة-اختبار");
                var cust = await cat.CreatePartyAsync("C-A1", "عميل الأعمار", PartyType.Customer);
                var sup = await cat.CreatePartyAsync("S-A1", "مورد الأعمار", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P-A1", "صنف أعمار", unit);
                var pu = (await repo.GetProductWithUnitsAsync(prod))!.Units.First().Id;
                var pur = sp.GetRequiredService<PurchaseInvoiceService>();
                var pid = await pur.CreateDraftAsync(new CreatePurchaseInvoiceInput(today.AddDays(-100), sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 40m)]));
                await pur.PostAsync(pid);
                var sal = sp.GetRequiredService<SalesInvoiceService>();
                var sid = await sal.CreateDraftAsync(new CreateSalesInvoiceInput(today.AddDays(-45), cust, null, wh, null, null, [new InvoiceLineInput(prod, pu, 1m, 200m)]));
                await sal.PostAsync(sid, new PostSalesOptions());
            }
            var vm = new ReportsViewModel(h.Services.GetRequiredService<IReportsGateway>());
            await vm.LoadAsync();
            vm.SelectedKind = ReportsViewModel.Kinds.Single(k => k.Kind == ReportKind.DebtAgingCustomers);
            vm.NeedsSingleDate.ShouldBeTrue();
            vm.FromText = today.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            await vm.RunAsync();
            vm.IsError.ShouldBeFalse(vm.Message);
            var row = vm.Table!.Rows.ShouldHaveSingleItem();
            row[0].ShouldBe("عميل الأعمار"); row[3].ShouldBe("من تاريخ الفاتورة"); row[4].ShouldBe("45"); row[5].ShouldBe("31 إلى 60");
            vm.Table.Summary.ShouldContain(x => x.StartsWith("31 إلى 60") && x.Replace(",", "").Contains("200"));
            vm.SelectedKind = ReportsViewModel.Kinds.Single(k => k.Kind == ReportKind.DebtAgingSuppliers);
            vm.FromText = today.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            await vm.RunAsync();
            vm.Table!.Rows.ShouldHaveSingleItem()[0].ShouldBe("مورد الأعمار");
            vm.Table.Summary.ShouldContain(x => x.StartsWith("أكتر من 90") && x.Replace(",", "").Contains("400"));
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }
}
