using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

/// Test-engineer extras: T-SAL-34a, T-SAL-16a edges, T-SAL-09b (shortfall refuse / credit).
public class QuickAddScanExtraTests
{
    sealed class Gw : ISalesInvoiceGateway
    {
        public CreateSalesInvoiceInput? Saved; public PostSalesOptions? Options;
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) => Task.FromResult<PriceSuggestion?>(null);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) { Saved = i; return Task.FromResult(Guid.NewGuid()); }
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) { Options = o; return Task.FromResult(new PostResult("1", [])); }
    }
    static ProductHit Hit(string n, string? bc = null, long price = 0) => new(Guid.NewGuid(), Guid.NewGuid(), n, "قطعة", Barcode: bc, DefaultPrice: Money.FromPiastres(price));
    static (SalesInvoiceViewModel Vm, Gw Gw, Action<TimeSpan> Adv) Make(params ProductHit[] items)
    {
        var t = new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc); var gw = new Gw();
        return (new SalesInvoiceViewModel(new InMemoryProductIndex(items), gw, () => t), gw, d => t += d);
    }

    [Fact] public async Task Unknown_barcode_is_trimmed_and_fires_every_time_and_adds_no_line()
    {
        var (vm, _, _) = Make(); var got = new List<string>(); vm.UnknownBarcode += got.Add;
        await vm.ScanAsync(" 999 "); await vm.ScanAsync("999");
        got.ShouldBe(["999", "999"]); vm.Lines.ShouldBeEmpty();
    }
    [Fact] public async Task Known_barcode_does_not_open_quick_add()
    {
        var (vm, _, _) = Make(Hit("بلية", "123")); var fired = false; vm.UnknownBarcode += _ => fired = true;
        await vm.ScanAsync("123"); fired.ShouldBeFalse(); vm.Lines.Count.ShouldBe(1);
    }
    [Fact] public async Task Merge_window_is_inclusive_at_2_seconds_and_closed_after()
    {
        var (vm, _, adv) = Make(Hit("بلية", "123"));
        await vm.ScanAsync("123"); adv(TimeSpan.FromSeconds(2)); await vm.ScanAsync("123");
        vm.Lines.Count.ShouldBe(1); vm.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(2));
        adv(TimeSpan.FromSeconds(2.01)); await vm.ScanAsync("123");
        vm.Lines.Count.ShouldBe(2);
    }
    [Fact] public async Task Different_barcodes_within_2s_stay_separate_lines()
    {
        var (vm, _, adv) = Make(Hit("أ", "1"), Hit("ب", "2"));
        await vm.ScanAsync("1"); adv(TimeSpan.FromSeconds(0.5)); await vm.ScanAsync("2");
        vm.Lines.Count.ShouldBe(2);
    }
    [Fact] public async Task T_SAL_09b_shortfall_is_refused_by_default()
    {
        var (vm, gw, _) = Make(); await vm.AddProductAsync(Hit("أ", price: 75000)); vm.ReceivedText = "500";
        vm.Change.ShouldBeNull(); vm.Shortfall!.Value.Piastres.ShouldBe(25000);
        await vm.SaveAndPostAsync(); vm.IsConfirmingWalkInShortfall.ShouldBeTrue(); gw.Saved.ShouldBeNull();   // walk-in: asks, posts nothing
        vm.CancelWalkInShortfallCommand.Execute(null); vm.IsConfirmingWalkInShortfall.ShouldBeFalse(); gw.Saved.ShouldBeNull();
        vm.ReceivedText = ""; vm.Shortfall!.Value.Piastres.ShouldBe(75000);   // empty box = nothing paid
        await vm.PayFullAndPostCommand.ExecuteAsync(null); gw.Saved.ShouldNotBeNull();
    }
    [Fact] public async Task T_SAL_09b_shortfall_as_credit_posts_when_chosen()
    {
        var (vm, gw, _) = Make(); await vm.AddProductAsync(Hit("أ", price: 75000)); vm.ReceivedText = "500"; 
        vm.CustomerId = Guid.NewGuid();                 // a named customer: the remainder is simply on credit, no extra step
        vm.Validate().ShouldBeEmpty(); await vm.SaveAndPostAsync();
        gw.Saved.ShouldNotBeNull(); vm.IsError.ShouldBeFalse(); vm.Change.ShouldBeNull();
    }
    [Fact] public async Task PO53_empty_paid_box_is_refused_at_posting_and_zero_is_accepted_for_a_named_customer()
    {
        var (vm, gw, _) = Make(); await vm.AddProductAsync(Hit("أ", price: 75000));
        await vm.SaveAndPostAsync(); vm.IsError.ShouldBeTrue(); vm.StatusMessage.ShouldContain("اكتب المبلغ المدفوع"); gw.Saved.ShouldBeNull();
        var (vm2, _, _) = Make(); await vm2.AddProductAsync(Hit("ب", price: 1000));
        await vm2.SaveDraftAsync(); vm2.IsError.ShouldBeFalse(vm2.StatusMessage);       // empty paid box is fine in a draft
        vm.CustomerId = Guid.NewGuid(); vm.ReceivedText = "0";
        await vm.SaveAndPostAsync(); vm.IsError.ShouldBeFalse(vm.StatusMessage); gw.Saved.ShouldNotBeNull();
    }
    [Fact] public async Task Fixed_amount_discount_changes_total_is_sent_as_amount_and_is_capped()
    {
        var (vm, gw, _) = Make(); await vm.AddProductAsync(Hit("أ", price: 100000));
        vm.IsDiscountOpen.ShouldBeFalse();                       // hidden until the button is pressed
        vm.ToggleDiscountCommand.Execute(null); vm.IsDiscountOpen.ShouldBeTrue();
        vm.UseDiscountAmountCommand.Execute(null); vm.InvoiceDiscountAmountText = "150";
        vm.DiscountAmount.Piastres.ShouldBe(15000); vm.Total.Piastres.ShouldBe(85000);
        vm.ReceivedText = "850"; await vm.SaveAndPostAsync(); vm.IsError.ShouldBeFalse(vm.StatusMessage);
        gw.Saved!.InvoiceDiscountKind.ShouldBe(DiscountKind.Amount); gw.Saved.InvoiceDiscountValue.ShouldBe(150m);
        vm.NewInvoice(); vm.IsDiscountOpen.ShouldBeFalse(); vm.IsAmountMode.ShouldBeFalse();   // a new invoice starts clean
    }
    [Fact] public async Task Percent_discount_mode_still_works_and_amount_larger_than_total_is_refused()
    {
        var (vm, gw, _) = Make(); await vm.AddProductAsync(Hit("أ", price: 100000));
        vm.UseDiscountPercentCommand.Execute(null); vm.InvoiceDiscountText = "10";
        vm.Total.Piastres.ShouldBe(90000);
        vm.UseDiscountAmountCommand.Execute(null); vm.InvoiceDiscountAmountText = "5000";
        vm.Validate().ShouldContain(x => x.Contains("الخصم أكبر"));
    }
}

public class DialogTests
{
    sealed class Gw : IQuickAddGateway
    {
        public (string Name, string? Bc, Money Price)? Got;
        public Task<ProductHit> CreateAsync(string name, string? barcode, Money price, CancellationToken ct = default)
        { Got = (name, barcode, price); return Task.FromResult(new ProductHit(Guid.NewGuid(), Guid.NewGuid(), name, "قطعة", Barcode: barcode, DefaultPrice: price)); }
    }
    sealed class Sg : ISalesInvoiceGateway
    {
        public string? Reason; public Guid? VoidedId;
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) => Task.FromResult<PriceSuggestion?>(null);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) => Task.FromResult(new PostResult("7", []));
        public Task VoidAsync(Guid id, string reason, CancellationToken ct = default) { Reason = reason; VoidedId = id; return Task.CompletedTask; }
    }

    [Fact] public async Task Unknown_barcode_opens_quick_add_and_saving_adds_the_item_to_the_invoice()
    {
        var qa = new Gw(); var vm = new SalesInvoiceViewModel(new InMemoryProductIndex([]), new Sg(), null, qa);
        await vm.ScanAsync("555");
        vm.QuickAdd.ShouldNotBeNull(); vm.QuickAdd!.Barcode.ShouldBe("555");
        vm.QuickAdd.SaveCommand.CanExecute(null).ShouldBeFalse();
        vm.QuickAdd.Name = "بلية جديدة"; vm.QuickAdd.PriceText = "12.5";
        vm.QuickAdd.SaveCommand.CanExecute(null).ShouldBeTrue();
        await vm.QuickAdd.SaveCommand.ExecuteAsync(null);
        await Task.Delay(50);
        qa.Got!.Value.Price.Piastres.ShouldBe(1250); qa.Got.Value.Bc.ShouldBe("555");
        vm.QuickAdd.ShouldBeNull(); vm.Lines.Count.ShouldBe(1);
    }

    [Fact] public async Task Void_needs_a_written_reason_and_a_posted_invoice()
    {
        var sg = new Sg(); var vm = new SalesInvoiceViewModel(new InMemoryProductIndex([new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة", DefaultPrice: Money.FromPiastres(1000))]), sg);
        vm.HandleAction("void-document"); vm.VoidDialog.ShouldBeNull(); vm.IsError.ShouldBeTrue();
        await vm.AddProductAsync((await new InMemoryProductIndex([new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة", DefaultPrice: Money.FromPiastres(1000))]).SearchAsync("بلية", 1))[0]);
        vm.ReceivedText = "1000"; await vm.SaveAndPostCommand.ExecuteAsync(null);
        vm.HandleAction("void-document"); vm.VoidDialog.ShouldNotBeNull();
        vm.VoidDialog!.ConfirmCommand.CanExecute(null).ShouldBeFalse();
        vm.VoidDialog.Reason = "   "; vm.VoidDialog.ConfirmCommand.CanExecute(null).ShouldBeFalse();
        vm.VoidDialog.Reason = "غلط في الصنف";
        vm.VoidDialog.ConfirmCommand.CanExecute(null).ShouldBeTrue();
        await vm.VoidDialog.ConfirmCommand.ExecuteAsync(null);
        sg.Reason.ShouldBe("غلط في الصنف"); vm.VoidDialog.ShouldBeNull();
    }
}

public class TrainingChipTests
{
    [Fact] public void Shell_exposes_training_flag_and_requests_the_right_switch()
    {
        var shell = new Alabed.Presentation.Core.ShellViewModel { IsTrainingMode = true };
        var seen = new List<Alabed.Presentation.Core.TrainingAction>(); shell.TrainingRequested += seen.Add;
        shell.NavigateCommand.Execute(Alabed.Presentation.Core.NavCatalog.Training);
        shell.NavigateCommand.Execute(Alabed.Presentation.Core.NavCatalog.TrainingWipe);
        seen.ShouldBe([Alabed.Presentation.Core.TrainingAction.Exit, Alabed.Presentation.Core.TrainingAction.Fresh]);
        new Alabed.Presentation.Core.ShellViewModel().IsTrainingMode.ShouldBeFalse();
    }
    [Fact] public void Main_window_chip_is_bound_to_the_shell_flag()
    {
        var xaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Views", "MainWindow.xaml"));
        xaml.ShouldContain("Binding IsTrainingMode"); xaml.ShouldContain("بيانات تدريب");
    }
}

public class PrintWiringTests
{
    sealed class Sg : ISalesInvoiceGateway
    {
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) => Task.FromResult<PriceSuggestion?>(null);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) => Task.FromResult(new PostResult("42", []));
    }
    sealed class P : IInvoicePrinter
    {
        public List<string> Calls = []; public Alabed.Printing.InvoicePrintModel? Last;
        public void Preview(Alabed.Printing.InvoicePrintModel m) { Calls.Add("preview"); Last = m; }
        public void PrintSilent(Alabed.Printing.InvoicePrintModel m) { Calls.Add("silent"); Last = m; }
    }
    static async Task<(SalesInvoiceViewModel, P)> Posted(bool silent = false, string received = "5000")
    {
        var hit = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة", DefaultPrice: Money.FromPiastres(125050));
        var p = new P(); var vm = new SalesInvoiceViewModel(new InMemoryProductIndex([hit]), new Sg()) { Printer = p, SilentPrintOnPost = silent };
        await vm.AddProductAsync(hit); vm.ReceivedText = received;
        await vm.SaveAndPostCommand.ExecuteAsync(null);
        return (vm, p);
    }

    [Fact] public async Task F10_previews_and_F12_prints_silently_the_posted_invoice()
    {
        var (vm, p) = await Posted(received: "2000");
        p.Calls.ShouldBeEmpty();
        vm.HandleAction("print"); vm.HandleAction("reprint");
        p.Calls.ShouldBe(["preview", "silent"]);
        p.Last!.Number.ShouldBe("42"); p.Last.Customer.ShouldBe("عميل نقدي");
        p.Last.AmountInWords.ShouldBe("فقط وقدره: ألف ومائتان وخمسون جنيها مصريا وخمسون قرشا لا غير"); // T-PRN-09a through the screen
        p.Last.Received.ShouldNotBeNull(); p.Last.Change.ShouldNotBeNull(); p.Last.PaymentType.ShouldBe("نقدي");
        p.Last.Lines.Count.ShouldBe(1); p.Last.ShowDiscountColumn.ShouldBeFalse();
    }
    [Fact] public async Task Reprint_still_prints_the_posted_invoice_after_the_screen_is_cleared()
    {
        var (vm, p) = await Posted(); vm.NewInvoice(); vm.HandleAction("reprint");
        p.Calls.ShouldBe(["silent"]); p.Last!.Lines.Count.ShouldBe(1);
    }
    [Fact] public async Task Silent_print_on_post_is_off_by_default_and_works_when_on()
    {
        (await Posted()).Item2.Calls.ShouldBeEmpty();
        (await Posted(silent: true)).Item2.Calls.ShouldBe(["silent"]);
    }
    [Fact] public void Print_before_any_post_says_so_and_prints_nothing()
    {
        var p = new P(); var vm = new SalesInvoiceViewModel(new InMemoryProductIndex([]), new Sg()) { Printer = p };
        vm.HandleAction("print"); p.Calls.ShouldBeEmpty(); vm.IsError.ShouldBeTrue();
    }
}
