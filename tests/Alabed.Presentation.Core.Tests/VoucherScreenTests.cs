using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Vouchers;
using Shouldly;
using Xunit;

public class VoucherScreenTests
{
    static VoucherViewModel Vm(PaymentDirection d, IVouchersGateway g) => new(g, d, () => new DateTime(2026, 11, 27, 10, 0, 0));

    [Fact]
    public void Grid_number_shows_a_hyphen_when_there_is_no_voucher_number_and_never_invents_one()
    {
        var none = new VoucherListRow(Guid.NewGuid(), "", new DateOnly(2026, 11, 30), "x", Money.FromPiastres(100), Money.FromPiastres(0), "نقدي");
        none.NumberText.ShouldBe("-");
        var numbered = none with { Number = "RV-5" };
        numbered.NumberText.ShouldBe("RV-5");
    }

    [Fact]
    public async Task Receipt_and_payment_voucher_work_end_to_end_through_the_real_gateway()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            using (var s = host.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                await cat.CreatePartyAsync("C1", "عميل النور", PartyType.Customer);
                await cat.CreatePartyAsync("S1", "مورد الفتح", PartyType.Supplier);
            }
            var gw = host.Services.GetRequiredService<IVouchersGateway>();

            var rc = Vm(PaymentDirection.Receipt, gw);
            await rc.LoadAsync();
            rc.Parties.Select(p => p.Name).ShouldBe(["عميل النور"]);   // the supplier is not offered, nor the walk-in cash customer
            rc.SelectedParty.ShouldNotBeNull();
            rc.AmountText = "250.50"; rc.Notes = "دفعة";
            await rc.RecordAsync();
            Assert.False(rc.IsError, rc.Message);
            rc.Message.ShouldContain("250.50");
            rc.Rows.Count.ShouldBe(1);
            rc.Rows[0].PartyName.ShouldBe("عميل النور");
            rc.Rows[0].Amount.Piastres.ShouldBe(25050);
            rc.Rows[0].Unallocated.Piastres.ShouldBe(25050);
            rc.Rows[0].DateText.ShouldBe("27/11/2026");

            rc.SelectedRow = rc.Rows[0];
            await rc.VoidAsync(); rc.IsError.ShouldBeTrue();          // reason is required
            rc.VoidReason = "غلط في المبلغ"; await rc.VoidAsync();
            Assert.False(rc.IsError, rc.Message);
            rc.Rows.Count.ShouldBe(0);

            var pay = Vm(PaymentDirection.Disbursement, gw);
            await pay.LoadAsync();
            pay.Parties.Select(p => p.Name).ShouldBe(["مورد الفتح"]);
            pay.AmountText = "1000"; await pay.RecordAsync();
            Assert.False(pay.IsError, pay.Message);
            pay.Rows.Single().Amount.Piastres.ShouldBe(100000);
        }
        finally { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(file) + "*")) try { File.Delete(f); } catch { } }
    }

    sealed class NoGw : IVouchersGateway
    {
        public Task<IReadOnlyList<VoucherParty>> PartiesAsync(PaymentDirection d, string? q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VoucherParty>>([]);
        public Task<IReadOnlyList<Alabed.Presentation.Core.Returns.PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Alabed.Presentation.Core.Returns.PaymentMethodOption>>([]);
        public Task<string> RecordAsync(DateOnly d, Guid p, PaymentDirection dir, decimal a, Guid m, string? n, CancellationToken ct = default, TimeOnly? time = null) => throw new InvalidOperationException("must not be called");
        public Task VoidAsync(Guid id, string r, CancellationToken ct = default) => Task.CompletedTask;
        public Task<VoucherPrintData?> PrintDataAsync(Guid id, CancellationToken ct = default) => Task.FromResult<VoucherPrintData?>(null);
        public Task<IReadOnlyList<VoucherListRow>> ListAsync(PaymentDirection d, DateOnly? f, string? n, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VoucherListRow>>([]);
    }

    [Fact]
    public async Task Missing_party_amount_and_bad_date_are_listed_in_plain_Arabic_and_nothing_is_recorded()
    {
        var vm = Vm(PaymentDirection.Receipt, new NoGw());
        vm.DateText = "99/99/2026"; vm.AmountText = "0";
        await vm.RecordAsync();
        vm.IsError.ShouldBeTrue();
        vm.Message.ShouldContain("اختار العميل"); vm.Message.ShouldContain("التاريخ"); vm.Message.ShouldContain("مبلغ"); vm.Message.ShouldContain("الخزينة");
    }

    [Fact]
    public void F4_and_F5_open_the_voucher_screens()
    {
        VoucherViewModel Make(NavItem i) => new(new NoGw(), i.Key == "receipt-voucher" ? PaymentDirection.Receipt : PaymentDirection.Disbursement);
        var shell = new ShellViewModel(Make2);
        object Make2(NavItem i) => i.Key is "receipt-voucher" or "payment-voucher" ? Make(i) : new object();
        shell.Execute("receipt-voucher"); shell.CurrentScreen.ShouldBeOfType<VoucherViewModel>().IsReceipt.ShouldBeTrue();
        shell.Execute("payment-voucher"); shell.CurrentScreen.ShouldBeOfType<VoucherViewModel>().IsReceipt.ShouldBeFalse();
    }

    // The list shows "من فاتورة X" for a voucher allocated to an invoice, empty for an unallocated one.
    [Fact]
    public void List_row_shows_the_source_invoice_number()
    {
        new VoucherListRow(Guid.NewGuid(), "RC-01", new DateOnly(2026, 11, 30), "أحمد", Money.FromPiastres(500), Money.Zero, "نقدي", "1042")
            .SourceText.ShouldBe("من فاتورة 1042");
        new VoucherListRow(Guid.NewGuid(), "RC-02", new DateOnly(2026, 11, 30), "أحمد", Money.FromPiastres(500), Money.FromPiastres(500), "نقدي")
            .SourceText.ShouldBe("");
    }
}
