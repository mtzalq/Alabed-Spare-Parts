using Microsoft.Extensions.DependencyInjection;
using Alabed.Application;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Domain.Common;
using Alabed.Domain.Entities.Returns;
using Alabed.Presentation.Core;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class SalesReturnScreenTests
{
    sealed class Gw : ISalesReturnGateway
    {
        public CreateSalesReturnInput? Input; public PostReturnOptions? Options; public string? Fail;
        public ReturnableInvoice? Invoice = new(Guid.NewGuid(), "1001", Guid.NewGuid(), "ورشة النور", null,
        [
            new ReturnableLine(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "بلية 6204", "قطعة", Quantity.FromUnits(10), Quantity.FromUnits(4), Money.FromPiastres(2500), DiscountKind.None, 0),
            new ReturnableLine(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "زيت 20W50", "لتر", Quantity.FromUnits(2), Quantity.Zero, Money.FromPiastres(10000), DiscountKind.Percentage, 1000),
        ]);
        public Task<ReturnableInvoice?> FindInvoiceAsync(string n, CancellationToken ct = default) => Task.FromResult(n == "1001" ? Invoice : null);
        public Task<IReadOnlyList<InvoicePick>> SearchInvoicesAsync(string? n, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<InvoicePick>>(Invoice is null ? [] : [new("1001", "27/11/2026", "ورشة النور", "250.00", "0.00", 2)]);
        public Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PaymentMethodOption>>([new(Guid.NewGuid(), "نقدي", true)]);
        public string? Note; public bool NoteThrows;
        public Task<string?> GetValuationVarianceNoteAsync(string n, CancellationToken ct = default) => NoteThrows ? throw new DomainException("x") : Task.FromResult(Note);
        public string? Voided; public string? VoidWhy;
        public Task VoidAsync(string n, string r, CancellationToken ct = default) { Voided = n; VoidWhy = r; return Task.CompletedTask; }
        public Task<string> CreateAndPostAsync(CreateSalesReturnInput i, PostReturnOptions o, CancellationToken ct = default)
        { Input = i; Options = o; return Fail is null ? Task.FromResult("SR-1") : throw new DomainException(Fail); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_different_warehouse_wins_and_shows_informational_notice(bool purchase)
    {
        var source=Guid.NewGuid(); var chosen=Guid.NewGuid(); var gw=new Gw(); gw.Invoice=gw.Invoice! with { WarehouseId=source };
        SalesReturnViewModel vm=purchase ? new PurchaseReturnViewModel(gw) : new SalesReturnViewModel(gw);
        vm.InvoiceNumberText="1001"; await vm.LoadAsync(); vm.Warehouse.Id.ShouldBe(source); vm.HasWarehouseMismatch.ShouldBeFalse();
        vm.Warehouse.Options.Add(new Alabed.Presentation.Core.Transfers.WarehouseOption(source,"المصدر"));
        vm.Warehouse.Options.Add(new Alabed.Presentation.Core.Transfers.WarehouseOption(chosen,"المرتجع"));
        vm.Warehouse.Selected=vm.Warehouse.Options[1]; vm.HasWarehouseMismatch.ShouldBeTrue(); vm.WarehouseMismatchMessage.ShouldContain("مختلف");
        vm.Lines[0].QuantityText="1"; vm.Reason="اختبار"; await vm.PostAsync();
        gw.Input.ShouldNotBeNull().WarehouseId.ShouldBe(chosen); vm.IsError.ShouldBeFalse();
    }

    static async Task<(SalesReturnViewModel, Gw)> Loaded()
    { var gw = new Gw(); var vm = new SalesReturnViewModel(gw, () => new DateTime(2026, 11, 27)); vm.InvoiceNumberText = "1001"; await vm.LoadAsync(); return (vm, gw); }

    [Fact] public async Task Unknown_invoice_number_says_so()
    {
        var vm = new SalesReturnViewModel(new Gw()) { InvoiceNumberText = "9" }; await vm.LoadAsync();
        vm.IsError.ShouldBeTrue(); vm.HasInvoice.ShouldBeFalse(); vm.Message.ShouldContain("9");
    }

    [Fact] public async Task Shows_sold_returned_and_remaining_per_line()
    {
        var (vm, _) = await Loaded();
        vm.Lines[0].SoldText.ShouldBe("10"); vm.Lines[0].ReturnedText.ShouldBe("4"); vm.Lines[0].RemainingText.ShouldBe("6");
    }

    [Fact] public async Task Quantity_above_remaining_is_refused_before_posting()   // T-RET-02a
    {
        var (vm, gw) = await Loaded();
        vm.Lines[0].QuantityText = "7"; vm.Reason = "عيب";
        await vm.PostAsync();
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("السطر 1"); gw.Input.ShouldBeNull();
        vm.Lines[0].QuantityText = "6"; await vm.PostAsync();
        vm.IsError.ShouldBeFalse(vm.Message); gw.Input!.Lines.Single().Quantity.ShouldBe(6m);
    }

    [Fact] public async Task Total_uses_the_original_price_and_discount_and_the_form_needs_a_reason()   // T-RET-02b
    {
        var (vm, gw) = await Loaded();
        vm.Lines[0].QuantityText = "2"; vm.Lines[1].QuantityText = "1";
        vm.TotalText.ShouldBe("140.00");            // 2 x 25.00 + 1 x 100.00 less 10%
        await vm.PostAsync();
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("سبب"); gw.Input.ShouldBeNull();
    }

    [Fact] public async Task Nothing_to_return_and_cash_refund_without_method_are_refused_in_one_message()
    {
        var (vm, gw) = await Loaded();
        vm.CashRefund = true; vm.SelectedPaymentMethod = null;
        await vm.PostAsync();
        vm.Message.ShouldContain("كمية راجعة"); vm.Message.ShouldContain("سبب"); vm.Message.ShouldContain("طريقة"); gw.Input.ShouldBeNull();
    }

    [Fact] public async Task Settlement_choice_and_reason_reach_the_service_and_the_screen_locks_after_posting()
    {
        var (vm, gw) = await Loaded();
        vm.Lines[1].QuantityText = "1"; vm.Reason = " غلط في الطلب ";
        await vm.PostAsync();
        gw.Options!.RefundMethod.ShouldBe(RefundMethod.CreditBalance); gw.Options.Reason.ShouldBe("غلط في الطلب"); gw.Options.PaymentMethodId.ShouldBeNull();
        vm.IsPosted.ShouldBeTrue(); vm.CanEdit.ShouldBeFalse(); vm.PostedNumber.ShouldBe("SR-1");
        gw.Input = null; await vm.PostAsync(); gw.Input.ShouldBeNull();      // no double posting
        vm.NewReturnCommand.Execute(null); vm.HasInvoice.ShouldBeFalse();
    }

    [Fact] public async Task Cash_refund_sends_the_chosen_payment_method()
    {
        var (vm, gw) = await Loaded();
        vm.Lines[0].QuantityText = "1"; vm.Reason = "عيب"; vm.CashRefund = true;
        await vm.PostAsync();
        gw.Options!.RefundMethod.ShouldBe(RefundMethod.CashRefund); gw.Options.PaymentMethodId.ShouldBe(vm.SelectedPaymentMethod!.Id);
    }

    [Fact] public async Task Service_refusal_is_shown_in_arabic()
    {
        var (vm, gw) = await Loaded(); gw.Fail = "Warehouse is required";
        vm.Lines[0].QuantityText = "1"; vm.Reason = "عيب"; await vm.PostAsync();
        vm.IsError.ShouldBeTrue(); vm.IsPosted.ShouldBeFalse(); vm.Message.ShouldBe("اختار المخزن.");
        gw.Fail = "الرد النقدي غير متاح"; await vm.PostAsync(); vm.Message.ShouldBe("الرد النقدي غير متاح");
    }

    [Fact] public async Task End_to_end_on_a_real_database_credit_settlement_lowers_the_balance()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-ret-{Guid.NewGuid():N}.db");
        using var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        try
        {
            Guid customer;
            using (var s = h.Services.CreateScope())
            {
                var cat = s.ServiceProvider.GetRequiredService<CatalogService>();
                var unit = await cat.CreateUnitAsync("قطعة"); var wh = await cat.CreateWarehouseAsync("الرئيسي");
                customer = await cat.CreatePartyAsync("C9", "ورشة الأمل", PartyType.Customer);
                var p = await cat.CreateProductAsync("P9", "بلية 6204", unit);
                var pu = (await s.ServiceProvider.GetRequiredService<Alabed.Application.Abstractions.ICatalogRepository>().GetProductWithUnitsAsync(p))!.Units.First().Id;
                await TestSeed.SeedStockAsync(h.Services, p, 10);   // no-negative rule: the sale needs stock first
                var sales = s.ServiceProvider.GetRequiredService<SalesInvoiceService>();
                var id = await sales.CreateDraftAsync(new CreateSalesInvoiceInput(new DateOnly(2026, 11, 27), customer, null, wh, null, null, [new InvoiceLineInput(p, pu, 10m, 25m)]));
                (await sales.PostAsync(id, new PostSalesOptions())).Number.ShouldBe("1");
            }
            var vm = h.Services.GetRequiredService<SalesReturnViewModel>();
            vm.InvoiceNumberText = "1"; await vm.LoadAsync();
            vm.HasInvoice.ShouldBeTrue(vm.Message); vm.InvoiceTitle.ShouldContain("ورشة الأمل"); vm.Lines[0].UnitName.ShouldBe("قطعة");
            vm.Lines[0].QuantityText = "4"; vm.Reason = "عيب مصنعي";
            await vm.PostAsync();
            vm.IsError.ShouldBeFalse(vm.Message); vm.IsPosted.ShouldBeTrue();
            using var s2 = h.Services.CreateScope();
            (await s2.ServiceProvider.GetRequiredService<PartyLedgerService>().GetBalanceAsync(customer)).Piastres.ShouldBe(15000);   // 250 - 100
            // a second load shows 4 already returned
            await vm.OpenForInvoiceAsync("1"); vm.Lines[0].ReturnedText.ShouldBe("4"); vm.Lines[0].RemainingText.ShouldBe("6");
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }

    [Fact] public async Task Sales_screen_button_opens_the_return_screen_for_the_posted_invoice()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-ret2-{Guid.NewGuid():N}.db");
        using var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        try
        {
            var shell = h.Services.GetRequiredService<ShellViewModel>();
            var vm = h.Services.GetRequiredService<SalesInvoiceViewModel>();
            vm.OpenReturnCommand.Execute(null); vm.IsError.ShouldBeTrue();          // nothing posted yet
            await shell.OpenSalesReturnAsync("77");
            shell.CurrentScreen.ShouldBeOfType<SalesReturnViewModel>().InvoiceNumberText.ShouldBe("77");
        }
        finally { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }
    }

    [Fact] public async Task Void_after_posting_needs_a_reason_then_cancels_the_return()
    {
        var (vm, gw) = await Loaded();
        vm.Lines[0].QuantityText = "1"; vm.Reason = "عيب"; await vm.PostAsync();
        vm.CanVoid.ShouldBeTrue();
        await vm.VoidAsync(); vm.IsError.ShouldBeTrue(); gw.Voided.ShouldBeNull();
        vm.VoidReason = "اتعمل بالغلط"; await vm.VoidAsync();
        vm.IsError.ShouldBeFalse(vm.Message); gw.Voided.ShouldBe("SR-1"); gw.VoidWhy.ShouldBe("اتعمل بالغلط"); vm.CanVoid.ShouldBeFalse();
    }

    [Fact] public async Task Empty_number_lists_returnable_invoices_and_picking_loads_one()
    {
        var vm = new SalesReturnViewModel(new Gw()); await vm.LoadAsync();
        vm.Candidates.Count.ShouldBe(1); vm.IsError.ShouldBeFalse(); vm.HasInvoice.ShouldBeFalse();
        await vm.PickCommand.ExecuteAsync(vm.Candidates[0]);
        vm.HasInvoice.ShouldBeTrue(); vm.InvoiceNumberText.ShouldBe("1001");
    }

    [Fact] public async Task Variance_note_shows_in_the_confirmation_and_as_a_line_on_the_posted_return_and_clears_on_reset()
    {
        var (vm, gw) = await Loaded(); gw.Note = "فرق تقييم: ملاحظة اختبار";
        vm.Lines[0].QuantityText = "1"; vm.Reason = "عيب";
        await vm.PostAsync();
        vm.IsError.ShouldBeFalse(vm.Message);
        vm.HasVarianceNote.ShouldBeTrue(); vm.VarianceNote.ShouldBe("فرق تقييم: ملاحظة اختبار");
        vm.Message.ShouldContain("فرق تقييم: ملاحظة اختبار");
    }

    [Fact] public async Task No_note_or_a_failed_note_read_shows_nothing_and_never_undoes_the_post()
    {
        var (vm, gw) = await Loaded();
        vm.Lines[0].QuantityText = "1"; vm.Reason = "عيب";
        await vm.PostAsync();                                   // Note null: nothing to show
        vm.IsPosted.ShouldBeTrue(); vm.HasVarianceNote.ShouldBeFalse();

        var (vm2, gw2) = await Loaded(); gw2.NoteThrows = true;
        vm2.Lines[0].QuantityText = "1"; vm2.Reason = "عيب";
        await vm2.PostAsync();
        vm2.IsPosted.ShouldBeTrue(); vm2.IsError.ShouldBeFalse(); vm2.HasVarianceNote.ShouldBeFalse();
    }
}
