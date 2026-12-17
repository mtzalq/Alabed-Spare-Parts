using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Application;
using Alabed.Composition;
using Alabed.Presentation.Core.Cheques;
using Alabed.Presentation.Core.Expenses;
using Alabed.Presentation.Core.Income;
using Alabed.Presentation.Core.Transfers;
using Alabed.Presentation.Core.Vouchers;
using Shouldly;
using Xunit;

/// <summary>One rule on every money screen (real host, production gateways): the single cash method is preselected; with several cash methods nothing is preselected (the user picks); never first-in-list.</summary>
public class PaymentMethodDefaultsHostTests
{
    private static async Task RunAsync(Func<IServiceProvider, Task> single, Func<IServiceProvider, Task> ambiguous)
    {
        var file = Path.Combine(Path.GetTempPath(), $"pm-def-{Guid.NewGuid():N}.db");
        var host = AppHost.Build(file); await AppHost.InitializeDatabaseAsync(host.Services);
        try
        {
            await single(host.Services);
            using (var s = host.Services.CreateScope()) await s.ServiceProvider.GetRequiredService<CatalogService>().CreatePaymentMethodAsync("خزينة تانية");
            await ambiguous(host.Services);
        }
        finally { host.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { file, file + "-wal", file + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }

    [Fact]
    public Task Expenses() => RunAsync(async sp =>
    { var vm = sp.GetRequiredService<ExpensesViewModel>(); await vm.LoadAsync(); vm.SelectedPaymentMethod!.IsCash.ShouldBeTrue(); },
    async sp => { var vm = sp.GetRequiredService<ExpensesViewModel>(); await vm.LoadAsync(); vm.SelectedPaymentMethod.ShouldBeNull(); });

    [Fact]
    public Task Income() => RunAsync(async sp =>
    { var vm = sp.GetRequiredService<IncomeViewModel>(); await vm.LoadAsync(); vm.SelectedPaymentMethod!.IsCash.ShouldBeTrue(); },
    async sp => { var vm = sp.GetRequiredService<IncomeViewModel>(); await vm.LoadAsync(); vm.SelectedPaymentMethod.ShouldBeNull(); });

    [Fact]
    public Task Vouchers() => RunAsync(async sp =>
    { var vm = new VoucherViewModel(sp.GetRequiredService<IVouchersGateway>(), Alabed.Domain.Common.PaymentDirection.Receipt); await vm.LoadAsync(); vm.SelectedPaymentMethod!.IsCash.ShouldBeTrue(); },
    async sp => { var vm = new VoucherViewModel(sp.GetRequiredService<IVouchersGateway>(), Alabed.Domain.Common.PaymentDirection.Receipt); await vm.LoadAsync(); vm.SelectedPaymentMethod.ShouldBeNull(); });

    [Fact]
    public Task Cheques() => RunAsync(async sp =>
    { var vm = sp.GetRequiredService<ChequesViewModel>(); await vm.LoadAsync(); vm.CollectMethod!.IsCash.ShouldBeTrue(); },
    async sp => { var vm = sp.GetRequiredService<ChequesViewModel>(); await vm.LoadAsync(); vm.CollectMethod.ShouldBeNull(); });

    [Fact]
    public Task Treasury_transfer_goes_from_the_cash_method_and_never_guesses_the_destination() => RunAsync(async sp =>
    { var vm = sp.GetRequiredService<TreasuryTransferViewModel>(); await vm.LoadAsync(); vm.FromMethod!.IsCash.ShouldBeTrue(); vm.ToMethod.ShouldBeNull(); },
    async sp => { var vm = sp.GetRequiredService<TreasuryTransferViewModel>(); await vm.LoadAsync(); vm.FromMethod.ShouldBeNull(); vm.ToMethod.ShouldBeNull(); });

    // Save refusal with two cash methods (real host). The method check runs next to the other field checks, so a valid amount is enough to see it; nothing is recorded.
    [Fact]
    public Task Expenses_save_is_refused_until_a_method_is_picked() => RunAsync(_ => Task.CompletedTask, async sp =>
    { var vm = sp.GetRequiredService<ExpensesViewModel>(); await vm.LoadAsync(); vm.AmountText = "10"; await vm.RecordAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار الخزينة"); vm.Rows.ShouldBeEmpty(); });

    [Fact]
    public Task Income_save_is_refused_until_a_method_is_picked() => RunAsync(_ => Task.CompletedTask, async sp =>
    { var vm = sp.GetRequiredService<IncomeViewModel>(); await vm.LoadAsync(); vm.AmountText = "10"; await vm.RecordAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار الخزينة"); vm.Rows.ShouldBeEmpty(); });

    [Fact]
    public Task Voucher_save_is_refused_until_a_method_is_picked() => RunAsync(_ => Task.CompletedTask, async sp =>
    { var vm = new VoucherViewModel(sp.GetRequiredService<IVouchersGateway>(), Alabed.Domain.Common.PaymentDirection.Receipt); await vm.LoadAsync(); vm.AmountText = "10"; await vm.RecordAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار الخزينة"); });

    [Fact]
    public Task Treasury_transfer_is_refused_until_both_methods_are_picked() => RunAsync(_ => Task.CompletedTask, async sp =>
    { var vm = sp.GetRequiredService<TreasuryTransferViewModel>(); await vm.LoadAsync(); vm.AmountText = "10"; await vm.TransferAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار الخزينة"); });

    [Fact]
    public Task Cheque_collect_is_refused_until_a_method_is_picked_and_the_cheque_stays_pending() => RunAsync(_ => Task.CompletedTask, async sp =>
    {
        Guid cust;
        using (var s = sp.CreateScope())
        {
            var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
            cust = await cat.CreatePartyAsync("C-1", "عميل الشيك", Alabed.Domain.Common.PartyType.Customer);
        }
        var vm = sp.GetRequiredService<ChequesViewModel>(); await vm.LoadAsync();
        vm.SelectedParty = vm.Parties.First(p => p.Name == "عميل الشيك");
        vm.NumberText = "1001"; vm.Bank = "بنك مصر"; vm.AmountText = "400";
        vm.DueDateText = DateOnly.FromDateTime(DateTime.Now).AddDays(10).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        await vm.RecordAsync(); vm.IsError.ShouldBeFalse(vm.Message);
        vm.CollectMethod.ShouldBeNull();
        vm.SelectedRow = vm.Rows[0]; await vm.CollectAsync();
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار الخزينة"); vm.Rows[0].IsPending.ShouldBeTrue();
    });

    private static async Task<Alabed.Presentation.Core.Returns.SalesReturnViewModel> LoadedReturnAsync(IServiceProvider sp, bool purchase)
    {
        Guid p, u, w, party;
        using (var s = sp.CreateScope())
        {
            var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
            w = await cat.CreateWarehouseAsync("الرئيسي"); var unit = await cat.CreateUnitAsync("قطعة");
            p = await cat.CreateProductAsync("P1", "صنف", unit);
            u = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(p))!.Units.Single().Id;
            party = await cat.CreatePartyAsync("S1", "طرف", purchase ? Alabed.Domain.Common.PartyType.Supplier : Alabed.Domain.Common.PartyType.Customer);
            var day = new DateOnly(2026, 11, 27);
            if (purchase) { var svc = s.ServiceProvider.GetRequiredService<PurchaseInvoiceService>(); await svc.PostAsync(await svc.CreateDraftAsync(new(day, party, null, w, null, null, [new Alabed.Application.InvoiceLineInput(p, u, 10m, 5m)]))); }
            else
            {
                await TestSeed.SeedStockAsync(sp, p, 10);
                var svc = s.ServiceProvider.GetRequiredService<SalesInvoiceService>();
                await svc.PostAsync(await svc.CreateDraftAsync(new(day, party, null, w, null, null, [new Alabed.Application.InvoiceLineInput(p, u, 4m, 25m)])), new Alabed.Application.PostSalesOptions(AllowCreditRemainder: true));
            }
        }
        Alabed.Presentation.Core.Returns.SalesReturnViewModel vm = purchase
            ? sp.GetRequiredService<Alabed.Presentation.Core.Returns.PurchaseReturnViewModel>()
            : sp.GetRequiredService<Alabed.Presentation.Core.Returns.SalesReturnViewModel>();
        vm.InvoiceNumberText = "1"; await vm.LoadAsync(); vm.IsError.ShouldBeFalse(vm.Message);
        return vm;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Cash_refund_is_refused_until_a_method_is_picked_on_sales_and_purchase_returns(bool purchase) => RunAsync(_ => Task.CompletedTask, async sp =>
    {
        var vm = await LoadedReturnAsync(sp, purchase);
        vm.SelectedPaymentMethod.ShouldBeNull();
        vm.Lines[0].QuantityText = "1"; vm.Reason = "عيب"; vm.CashRefund = true;
        await vm.PostAsync();
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اختار طريقة الرد النقدي"); vm.IsPosted.ShouldBeFalse();
    });
}
