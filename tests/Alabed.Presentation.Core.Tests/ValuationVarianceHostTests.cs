using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Reports;
using Alabed.Presentation.Core.Returns;
using Shouldly;
using Xunit;

public class ValuationVarianceHostTests
{
    // Buy 10 @ 30 (A), buy 10 @ 10 (B), sell 10 (moves pool to 10 / 200), return all 10 of A at 30: credit 300, stock out 200.
    static async Task<(Microsoft.Extensions.Hosting.IHost H, string F, string ANumber)> Build(bool withReturnLinked)
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-vv-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        await h.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
        var today = DateOnly.FromDateTime(DateTime.Now);
        using var s = h.Services.CreateScope(); var sp = s.ServiceProvider;
        var cat = sp.GetRequiredService<CatalogService>();
        var unit = await cat.CreateUnitAsync("قطعة");
        var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
        var cust = await cat.CreatePartyAsync("C1", "عميل", PartyType.Customer);
        var prod = await cat.CreateProductAsync("P1", "بلية", unit);
        var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
        Guid wh = (await sp.GetRequiredService<ICatalogRepository>().ListWarehousesAsync()).FirstOrDefault()?.Id ?? await cat.CreateWarehouseAsync("الرئيسي");
        var pur = sp.GetRequiredService<PurchaseInvoiceService>();
        async Task<string> Buy(decimal c)
        {
            var id = await pur.CreateDraftAsync(new CreatePurchaseInvoiceInput(today, sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, c)]));
            return (await pur.PostAsync(id)).Number;
        }
        var a = await Buy(30m); await Buy(10m);
        var sales = sp.GetRequiredService<SalesInvoiceService>();
        var sid = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(today, cust, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 99m)]));
        await sales.PostAsync(sid, new PostSalesOptions());
        return (h, f, a);
    }

    [Fact]
    public async Task Clamped_supplier_return_shows_a_plain_note_in_the_message_and_stays_readable_later_and_profit_report_line_is_signed()
    {
        var (h, f, a) = await Build(true);
        try
        {
            var vm = h.Services.GetRequiredService<PurchaseReturnViewModel>();
            vm.InvoiceNumberText = a; await vm.LoadAsync(); vm.IsError.ShouldBeFalse();
            vm.Lines[0].QuantityText = "10"; vm.Reason = "تالف";
            await vm.PostAsync();
            vm.IsPosted.ShouldBeTrue(); vm.IsError.ShouldBeFalse();
            vm.HasVarianceNote.ShouldBeTrue();
            vm.VarianceNote!.ShouldStartWith("فرق تقييم");
            vm.Message.ShouldContain(vm.VarianceNote!);
            ReturnsText.Arabic(vm.VarianceNote!).ShouldBe(vm.VarianceNote!);   // Arabic backend text passes through untouched

            // later read for an old return, by number, through the production gateway
            var gw = h.Services.GetRequiredService<IServiceScopeFactory>();
            var g = new ScopedPurchaseReturnGateway(gw);
            using (var s = gw.CreateScope())
            {
                var posted = await s.ServiceProvider.GetRequiredService<IPurchaseReturnRepository>().ListPostedAsync(null, default);
                (await g.GetValuationVarianceNoteAsync(posted.Single().Number!)).ShouldBe(vm.VarianceNote);
            }
            (await g.GetValuationVarianceNoteAsync("no-such")).ShouldBeNull();

            var rep = h.Services.GetRequiredService<IReportsGateway>();
            var t = await rep.RunAsync(ReportKind.SalesProfit, null, DateOnly.FromDateTime(DateTime.Now).AddDays(-1), DateOnly.FromDateTime(DateTime.Now).AddDays(1));
            t.Summary.ShouldContain(x => x.StartsWith("فروق تقييم مرتجعات شراء"));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(f)) File.Delete(f); }
    }

    [Fact]
    public async Task Plain_supplier_return_has_no_note_and_no_profit_line()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-vv-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        try
        {
            await h.Services.GetRequiredService<Alabed.Presentation.Core.Settings.IInventorySettings>().SetTrackingAsync(true);
            var today = DateOnly.FromDateTime(DateTime.Now); string num;
            using (var s = h.Services.CreateScope())
            {
                var sp = s.ServiceProvider; var cat = sp.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة"); var sup = await cat.CreatePartyAsync("S1", "مورد", PartyType.Supplier);
                var prod = await cat.CreateProductAsync("P1", "بلية", unit);
                var pu = (await sp.GetRequiredService<ICatalogRepository>().GetProductWithUnitsAsync(prod))!.Units.First().Id;
                Guid wh = (await sp.GetRequiredService<ICatalogRepository>().ListWarehousesAsync()).FirstOrDefault()?.Id ?? await cat.CreateWarehouseAsync("الرئيسي"); var pur = sp.GetRequiredService<PurchaseInvoiceService>();
                num = (await pur.PostAsync(await pur.CreateDraftAsync(new CreatePurchaseInvoiceInput(today, sup, null, wh, null, null, [new InvoiceLineInput(prod, pu, 10m, 5m)])))).Number;
            }
            var vm = h.Services.GetRequiredService<PurchaseReturnViewModel>();
            vm.InvoiceNumberText = num; await vm.LoadAsync(); vm.Lines[0].QuantityText = "4"; vm.Reason = "تالف";
            await vm.PostAsync(); vm.IsPosted.ShouldBeTrue(); vm.HasVarianceNote.ShouldBeFalse();
            var t = await h.Services.GetRequiredService<IReportsGateway>().RunAsync(ReportKind.SalesProfit, null, today.AddDays(-1), today.AddDays(1));
            t.Summary.ShouldNotContain(x => x.Contains("فروق تقييم"));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(f)) File.Delete(f); }
    }
}
