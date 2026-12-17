using Alabed.Application;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Shouldly;
using Xunit;

public class SalesTests
{
    sealed class FakeGateway : ISalesInvoiceGateway
    {
        public string? VoidReason; public Task VoidAsync(Guid invoiceId, string reason, CancellationToken ct = default) { VoidReason = reason; return Task.CompletedTask; }
        public PriceSuggestion? Suggestion; public CreateSalesInvoiceInput? Saved; public PostSalesOptions? Options;
        public List<CustomerBriefRow> Brief = [];
        public Task<IReadOnlyList<CustomerBriefRow>> CustomerBriefAsync(Guid customerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CustomerBriefRow>>(Brief);
        public (bool Ok, decimal OnHand, string? Message) CanSell = (true, 1_000_000m, null);
        public Task<(bool Ok, decimal OnHand, string? Message)> CheckCanSellAsync(Guid productId, decimal quantity = 0m, decimal factor = 1m, CancellationToken ct = default)
        {
            if (!CanSell.Ok) return Task.FromResult(CanSell);
            if (quantity * factor > CanSell.OnHand) return Task.FromResult((false, CanSell.OnHand, $"الرصيد المتاح {CanSell.OnHand} بس، مينفعش تبيع أكتر من كده."));
            return Task.FromResult(CanSell);
        }
        public Task<PriceSuggestion?> SuggestPriceAsync(Guid u, Guid? c, CancellationToken ct = default) => Task.FromResult(Suggestion);
        public Task<Guid> SaveDraftAsync(CreateSalesInvoiceInput i, CancellationToken ct = default) { Saved = i; return Task.FromResult(Guid.NewGuid()); }
        public Task<PostResult> PostAsync(Guid id, PostSalesOptions o, CancellationToken ct = default) { Options = o; return Task.FromResult(new PostResult("1042", [])); }
    }

    static ProductHit Hit(string name, string unit = "قطعة", string? barcode = null, long price = 0) =>
        new(Guid.NewGuid(), Guid.NewGuid(), name, unit, Barcode: barcode, DefaultPrice: Money.FromPiastres(price));

    static (SalesInvoiceViewModel Vm, FakeGateway Gw, Func<DateTime> Clock, Action<TimeSpan> Advance) Make(params ProductHit[] items)
    {
        var t = new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);
        var gw = new FakeGateway();
        return (new SalesInvoiceViewModel(new InMemoryProductIndex(items), gw, () => t), gw, () => t, d => t += d);
    }

    // --- search ---
    [Theory]
    [InlineData("ابريق", "إبريق ألمونيوم")] [InlineData("زجاجه", "زجاجة مياه")] [InlineData("امامي", "رفرف أمامي")]
    [InlineData("بطاريه", "بطارية جافة")] [InlineData("بليه", "بلية 30205")]
    public async Task Search_ignores_hamza_taa_marbuta_and_yaa(string query, string stored)
    {
        var idx = new InMemoryProductIndex([Hit(stored), Hit("طقم مسمار هوجن")]);
        (await idx.SearchAsync(query, 10)).Select(h => h.Name).ShouldContain(stored);
    }

    [Fact] public async Task Sample_file_search_finds_spelling_variants()
    {
        var names = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "data", "sample-items.txt")).Skip(1)
            .Where(l => l.Trim().Length > 0).Distinct().ToList();
        names.Count.ShouldBe(1083 + 0, "sample file should have 1083 unique rows (PO-45)");
        var idx = new InMemoryProductIndex(names.Select(n => Hit(n.Trim())));
        (await idx.SearchAsync("بليه", 50)).ShouldContain(h => h.Name.StartsWith("بلية 30205"));
        (await idx.SearchAsync("بطاريه", 50)).ShouldNotBeEmpty();
        (await idx.SearchAsync("امامي", 50)).ShouldNotBeEmpty();
    }

    // --- entry ---
    [Fact] public void Quantity_cell_forms()
    {
        var units = new[] { "قطعة", "علبة" };
        LineEntry.Parse("3*100", units).ShouldBe(new LineEntryResult(3000, 10000, null));
        LineEntry.Parse("٣*١٠٠", units).ShouldBe(new LineEntryResult(3000, 10000, null));
        LineEntry.Parse("2علبة", units).ShouldBe(new LineEntryResult(2000, null, "علبة"));
        LineEntry.Parse("2 علبة", units).ShouldBe(new LineEntryResult(2000, null, "علبة"));
        LineEntry.Parse("2.5", units).ShouldBe(new LineEntryResult(2500, null, null));
        LineEntry.Parse("2كرتونة", units).ShouldBeNull();
        LineEntry.Parse("abc", units).ShouldBeNull();
    }

    [Theory] [InlineData("12.5", 1250L)] [InlineData("12.345", 1235L)] [InlineData("12.344", 1234L)] [InlineData("12,5", 1250L)] [InlineData("-1", null)] [InlineData("x", null)]
    public void Price_over_two_decimals_rounds_on_entry(string text, long? expected) => LineEntry.ParsePricePiastres(text).ShouldBe(expected);

    // --- totals ---
    [Fact] public async Task Totals_follow_domain_pricing_with_line_and_invoice_discount()
    {
        var (vm, _, _, _) = Make();
        var a = Hit("أ", price: 6850); var b = Hit("ب", price: 4200);
        await vm.AddProductAsync(a); await vm.AddProductAsync(b);
        vm.Lines[0].Quantity = Quantity.FromUnits(12);                 // 822.00
        vm.Lines[1].Quantity = Quantity.FromUnits(6);                  // 252.00
        vm.Lines[1].DiscountPercentHundredths = 500;                   // -5% => 239.40
        vm.Subtotal.ShouldBe(Money.FromPiastres(82200 + 23940));
        vm.InvoiceDiscountPercentHundredths = 1000;                    // -10%
        vm.Total.ShouldBe(Money.FromPiastres(106140 - 10614));
    }

    // --- cash ---
    [Fact] public async Task Change_is_derived_and_never_negative()
    {
        var (vm, _, _, _) = Make();
        await vm.AddProductAsync(Hit("س", price: 75000));
        vm.ReceivedText = "1000"; vm.Change.ShouldBe(Money.FromPiastres(25000)); vm.Shortfall.ShouldBeNull();   // T-SAL-09a
        vm.ReceivedText = "700";   vm.Change.ShouldBeNull(); vm.Shortfall.ShouldBe(Money.FromPiastres(5000));   // T-SAL-09b
    }


    [Fact] public async Task Remaining_is_net_after_discount_minus_paid_in_both_discount_modes()
    {
        var (vm, _, _, _) = Make();
        await vm.AddProductAsync(Hit("س", price: 84900));               // 849.00
        vm.InvoiceDiscountPercentHundredths = 500;                      // -5% => net 806.55
        vm.ReceivedText = "500";
        vm.Total.ShouldBe(Money.FromPiastres(80655));
        vm.Shortfall.ShouldBe(Money.FromPiastres(30655));               // 806.55 - 500, not 849 - 500
        vm.RemainingText.ShouldBe(Fmt.Money(Money.FromPiastres(30655)));
        vm.ReceivedText = "";                                            // empty paid: remaining is the whole net
        vm.Shortfall.ShouldBe(Money.FromPiastres(80655));
        vm.InvoiceDiscountPercentHundredths = 0;                        // discount removed after paid typed
        vm.ReceivedText = "500";
        vm.Shortfall.ShouldBe(Money.FromPiastres(34900));
    }

    // --- scan ---
    [Fact] public async Task Same_barcode_twice_within_2s_makes_one_line_qty_2()
    {
        var (vm, _, _, adv) = Make(Hit("بلية", barcode: "123"));
        await vm.ScanAsync("123"); adv(TimeSpan.FromSeconds(1)); await vm.ScanAsync("123");
        vm.Lines.Count.ShouldBe(1); vm.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(2));
        adv(TimeSpan.FromSeconds(3)); await vm.ScanAsync("123");   // later scan: a new line
        vm.Lines.Count.ShouldBe(2);
    }

    [Fact] public async Task Unknown_barcode_raises_quick_add_with_the_barcode_and_error_sound()
    {
        var (vm, _, _, _) = Make(); string? got = null; SoundKind? snd = null;
        vm.UnknownBarcode += b => got = b; vm.SoundRequested += s => snd = s;
        await vm.ScanAsync("999"); got.ShouldBe("999"); snd.ShouldBe(SoundKind.Error); vm.Lines.ShouldBeEmpty(); vm.IsError.ShouldBeTrue();
    }

    // --- validation + posting ---
    [Fact] public async Task One_message_lists_every_zero_line()   // T-SAL-17a
    {
        var (vm, gw, _, _) = Make();
        await vm.AddProductAsync(Hit("أ", price: 0));                       // zero price
        await vm.AddProductAsync(Hit("ب", price: 500)); vm.Lines[1].Quantity = Quantity.Zero;   // zero qty
        await vm.SaveAndPostAsync();
        vm.IsError.ShouldBeTrue(); vm.StatusMessage.ShouldContain("السطر 2"); vm.StatusMessage.ShouldContain("السطر 1");
        gw.Saved.ShouldBeNull();
    }

    [Fact] public async Task Empty_invoice_is_refused() { var (vm, gw, _, _) = Make(); await vm.SaveAndPostAsync(); vm.IsError.ShouldBeTrue(); gw.Saved.ShouldBeNull(); }

    [Fact] public async Task Post_sends_decimals_cash_received_and_cash_customer_and_reports_number()
    {
        var (vm, gw, _, _) = Make();
        await vm.AddProductAsync(Hit("س", price: 75000)); vm.ReceivedText = "1000";
        await vm.SaveAndPostAsync();
        vm.PostedNumber.ShouldBe("1042"); vm.IsError.ShouldBeFalse();
        gw.Saved!.CustomerId.ShouldBeNull();                       // T-SAL-01b cash customer
        gw.Saved.Lines[0].UnitPrice.ShouldBe(750m); gw.Saved.Lines[0].Quantity.ShouldBe(1m);
        gw.Options!.ReceivedAmount.ShouldBe(1000m);
    }

    [Fact] public async Task Shortfall_is_refused_unless_user_chose_credit()
    {
        var (vm, gw, _, _) = Make();
        await vm.AddProductAsync(Hit("س", price: 75000)); vm.ReceivedText = "700";
        await vm.SaveAndPostAsync(); vm.IsConfirmingWalkInShortfall.ShouldBeTrue(); gw.Saved.ShouldBeNull();   // cash customer: asked, nothing posted
        vm.CustomerId = Guid.NewGuid(); await vm.SaveAndPostAsync(); vm.PostedNumber.ShouldBe("1042");
    }

    [Fact] public async Task Suggested_price_is_used_but_user_can_overtype()   // PO-25
    {
        var (vm, gw, _, _) = Make(); gw.Suggestion = new PriceSuggestion(Money.FromPiastres(4200), "CustomerLastPrice");
        await vm.AddProductAsync(Hit("س", price: 1000));
        vm.Lines[0].Price.ShouldBe(Money.FromPiastres(4200));
        vm.ApplyQuantityText(vm.Lines[0], "2*45").ShouldBeTrue();
        vm.Lines[0].Price.ShouldBe(Money.FromPiastres(4500)); vm.Lines[0].Quantity.ShouldBe(Quantity.FromUnits(2));
    }

    [Fact] public async Task Quantity_text_with_unit_switches_to_the_sibling_unit()
    {
        var piece = Hit("بلية"); var box = piece with { ProductUnitId = Guid.NewGuid(), UnitName = "علبة" };
        var (vm, _, _, _) = Make(); await vm.AddProductAsync(piece, [piece, box]);
        vm.ApplyQuantityText(vm.Lines[0], "2علبة").ShouldBeTrue();
        vm.Lines[0].Hit.ProductUnitId.ShouldBe(box.ProductUnitId);
    }

    [Fact] public async Task Invoice_time_is_picked_in_12h_and_sent_with_the_invoice_and_a_new_invoice_starts_at_now()
    {
        var (vm, _, _, _) = Make();
        await vm.AddProductAsync(Hit("س", price: 1000));
        vm.TimeText = "2:30 م";
        vm.BuildInput().Time.ShouldBe(new TimeOnly(14, 30));
        vm.DateText = "05/12/2026"; vm.Date.ShouldBe(new DateOnly(2026, 12, 5));
        vm.TimeText = "garbage"; vm.BuildInput().Time.ShouldBeNull();                     // backend then uses local now
        vm.NewInvoice();
        Alabed.Presentation.Core.Common.AppFormat.TryParseTime(vm.TimeText, out _).ShouldBeTrue();   // reset to a real 12h time
        vm.Date.ShouldNotBe(new DateOnly(2026, 12, 5));                    // back to the clock date, not the old picked one
    }

    // DEF-142: the print model carries the invoice's own date+time so the PDF save name is "فاتورة-{number} {yyyy-MM-dd h-mm ص/م}.pdf"
    [Fact] public async Task Print_model_file_stamp_uses_the_invoice_date_and_picked_time()
    {
        var (vm, _, _, _) = Make();
        await vm.AddProductAsync(Hit("س", price: 1000));
        vm.DateText = "05/12/2026"; vm.TimeText = "2:30 م";
        vm.BuildPrintModel("1042").FileStamp.ShouldBe(new DateTime(2026, 12, 5, 14, 30, 0));
        Alabed.Presentation.Core.Common.ExportLocations.FileName("فاتورة-1042", new DateTime(2026, 12, 5, 14, 30, 0), "pdf")
            .ShouldBe("فاتورة-1042 2026-12-05 2-30 م.pdf");
    }
    // B (no negative stock): a product at zero balance is refused with the backend's message; a sellable one shows its balance beside the box.
    [Fact] public async Task Selling_a_zero_balance_product_is_refused_and_a_sellable_one_shows_its_balance()
    {
        var (vm, gw, _, _) = Make();
        var hit = Hit("س", price: 1000);
        gw.CanSell = (false, 0m, "الصنف ده رصيده صفر، مينفعش يتباع.");
        await vm.AddProductAsync(hit);
        vm.Lines.ShouldBeEmpty(); vm.StatusMessage.ShouldContain("رصيده صفر"); vm.PickedBalanceText.ShouldBe("");
        gw.CanSell = (true, 12m, null);
        await vm.AddProductAsync(hit);
        vm.Lines.Count.ShouldBe(1); vm.PickedBalanceText.ShouldBe("الرصيد: 12 قطعة");
    }

    // C: picking a product stages it in the add row with its suggested price; Enter on السعر adds the line.
    [Fact] public async Task The_add_row_stages_a_product_and_commits_qty_and_price()
    {
        var (vm, gw, _, _) = Make();
        var hit = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة", DefaultPrice: Money.FromPiastres(12_000));
        await vm.BeginAddAsync(hit);
        vm.HasPendingAdd.ShouldBeTrue();
        vm.PendingProductText.ShouldContain("بلية");
        vm.AddQtyText.ShouldBe("1");
        vm.AddPriceText.ShouldBe("120.00");
        vm.AddLineTotalText.ShouldContain("120");
        vm.Lines.ShouldBeEmpty();                                  // nothing is added before the price Enter
        vm.AddQtyText = "3"; vm.AddPriceText = "100";
        vm.AddLineTotalText.ShouldContain("300");
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.HasPendingAdd.ShouldBeFalse();
        var line = vm.Lines.Single();
        line.Quantity.ToUnits().ShouldBe(3m); line.Price.Piastres.ShouldBe(10_000);
    }

    // C+B: committing a staged quantity beyond the balance refuses and keeps the add row staged.
    [Fact] public async Task The_add_row_refuses_a_quantity_beyond_the_balance()
    {
        var (vm, gw, _, _) = Make();
        var box = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "علبة", BasePerUnit: 12);
        gw.CanSell = (true, 24m, null);
        await vm.BeginAddAsync(box, [box]);
        vm.AddQtyText = "3";                                       // 3 boxes = 36 > 24
        await vm.CommitPendingAddCommand.ExecuteAsync(null);
        vm.Lines.ShouldBeEmpty();
        vm.HasPendingAdd.ShouldBeTrue();                           // the row stays staged so the user can fix the quantity
        vm.StatusMessage.ShouldContain("مينفعش تبيع أكتر");
    }

    // B: a refused unit-switch edit rolls back quantity AND unit atomically (the unit carries the conversion factor).
    [Fact] public async Task A_refused_unit_switch_restores_the_previous_unit_and_quantity()
    {
        var (vm, gw, _, _) = Make();
        var piece = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة");
        var box = piece with { ProductUnitId = Guid.NewGuid(), UnitName = "علبة", BasePerUnit = 12 };
        gw.CanSell = (true, 100m, null);                                   // 100 pieces = 8 boxes + 4
        await vm.AddProductAsync(piece, [piece, box]);
        var line = vm.Lines[0];                                            // 1 قطعة
        vm.ApplyQuantityText(line, "9علبة").ShouldBeTrue();                // 108 > 100: refused
        await Task.Delay(50);
        line.UnitName.ShouldBe("قطعة");                                    // unit rolled back, not just the quantity
        line.Quantity.ToUnits().ShouldBe(1m);
        vm.ApplyQuantityText(line, "2علبة").ShouldBeTrue();                // a rapid valid edit afterwards still works
        await Task.Delay(50);
        line.UnitName.ShouldBe("علبة");
        line.Quantity.ToUnits().ShouldBe(2m);
    }

    // E: picking a customer shows his previous invoices; the cash customer shows none.
    [Fact] public async Task Picking_a_customer_shows_his_invoice_brief()
    {
        var (vm, gw, _, _) = Make();
        gw.Brief = [new CustomerBriefRow(Guid.NewGuid(), "7", new DateOnly(2026, 11, 28), new TimeOnly(14, 30), 3, Money.FromPiastres(12_500))];
        vm.CustomerId = Guid.NewGuid();
        await vm.RefreshCustomerBriefAsync();
        vm.IsShowingCustomerBrief.ShouldBeTrue();
        vm.CustomerBriefItems.Single().Text.ShouldContain("28/11/2026");
        vm.CustomerBriefItems.Single().Text.ShouldContain("2:30 م");
        vm.CustomerBriefItems.Single().Text.ShouldContain("3 أصناف");
        vm.CustomerId = null;
        await vm.RefreshCustomerBriefAsync();
        vm.IsShowingCustomerBrief.ShouldBeFalse();
    }

    // B: a typed quantity beyond the balance (converted by the unit factor) is refused and reverted.
    [Fact] public async Task A_quantity_beyond_the_balance_is_reverted_with_the_backend_message()
    {
        var (vm, gw, _, _) = Make();
        var box = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "بلية", "علبة", BasePerUnit: 12);
        gw.CanSell = (true, 24m, null);                                  // 24 pieces = 2 boxes
        await vm.AddProductAsync(box, [box]);
        vm.Lines.Count.ShouldBe(1); vm.PickedBalanceText.ShouldBe("الرصيد: 2 علبة");
        vm.ApplyQuantityText(vm.Lines[0], "3").ShouldBeTrue();           // 3 boxes = 36 > 24
        await Task.Delay(50);                                            // the stock check is async
        vm.Lines[0].Quantity.ToUnits().ShouldBe(1m);                     // reverted
        vm.StatusMessage.ShouldContain("مينفعش تبيع أكتر");
    }

    [Fact] public async Task The_arrow_button_lists_all_products()
    {
        var (vm, _, _, _) = Make(Hit("بلية"), Hit("زجاجة مياه"));
        await vm.ListAllProductsCommand.ExecuteAsync(null);
        vm.SearchResults.Select(r => r.Name).ShouldBe(["بلية", "زجاجة مياه"], ignoreOrder: true);
        vm.SearchText.ShouldBe("");   // the box stays untouched
    }
}
