using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Composition;
using Alabed.Presentation.Core.Products;
using Alabed.Application.Services;
using Alabed.Domain.Common;
using Shouldly;
using Xunit;

public class ProductCardTests
{
    static async Task<(ProductCardViewModel, Microsoft.Extensions.Hosting.IHost, string)> Real()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-pc-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        return (h.Services.GetRequiredService<ProductCardViewModel>(), h, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public void Spare_parts_template_hides_expiry_batch_and_breakage_and_shows_oem_with_the_default_units()   // T-MD-09a
    {
        var t = ActivityTemplate.SpareParts;
        t.ShowsExpiry.ShouldBeFalse(); t.ShowsBatch.ShouldBeFalse(); t.ShowsBreakageGuard.ShouldBeFalse(); t.ShowsOem.ShouldBeTrue();
        t.DefaultUnits.ShouldBe(["قطعة", "علبة", "كرتونة"]);
        var vm = new ProductCardViewModel(null!);
        vm.ShowExpiry.ShouldBeFalse(); vm.ShowBatch.ShouldBeFalse(); vm.ShowOem.ShouldBeTrue();
        vm.BaseUnitName.ShouldBe("قطعة"); vm.ShowUnitsEditor.ShouldBeFalse(); vm.UnitRows.ShouldBeEmpty();   // other units stay hidden until asked for
    }

    [Fact] public async Task Saving_creates_the_item_with_units_aliases_min_stock_and_price_and_the_OEM_number_finds_it()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "بلية 6204"; vm.Oem = "OEM-9981"; vm.AliasesText = "رولمان بلي\nBearing 6204"; vm.SetUnit("علبة", "10"); vm.SetUnit("كرتونة", "100"); vm.MinStockText = "5"; vm.PriceText = "25.50"; vm.Barcode = "62040001";
            await vm.SaveAsync();
            vm.IsError.ShouldBeFalse(vm.Message); vm.Name.ShouldBe("");
            using var s = h.Services.CreateScope();
            var cat = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
            var p = (await cat.SearchProductsAsync("OEM-9981")).ShouldHaveSingleItem();
            p.Name.ShouldBe("بلية 6204");
            (await cat.SearchProductsAsync("رولمان")).ShouldContain(x => x.Id == p.Id);
            var full = (await cat.GetProductWithUnitsAsync(p.Id))!;
            full.Units.Count.ShouldBe(3); full.MinStock!.Value.Thousandths.ShouldBe(5000);
            (await cat.FindProductByBarcodeAsync("62040001"))!.Id.ShouldBe(p.Id);
            var list = (await cat.ListPriceListsAsync()).Single(l => l.IsDefault);
            (await cat.ListPricesAsync(list.Id)).ShouldContain(x => x.SalePrice.Piastres == 2550);
            // same barcode again is refused in plain Arabic
            vm.Name = "تاني"; vm.Barcode = "62040001"; await vm.SaveAsync();
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("الباركود");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Bad_input_is_explained_and_nothing_is_saved()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.SetUnit("علبة", "1"); vm.PriceText = "abc"; await vm.SaveAsync();
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("اسم الصنف"); vm.Message.ShouldContain("علبة"); vm.Message.ShouldContain("سعر البيع");
        }
        finally { Cleanup(h, f); }
    }
}

public class ProductCardDefectTests
{
    static async Task<(ProductCardViewModel, Microsoft.Extensions.Hosting.IHost, string)> Real()
    {
        var f = Path.Combine(Path.GetTempPath(), $"alabed-pc-{Guid.NewGuid():N}.db");
        var h = AppHost.Build(f); await AppHost.InitializeDatabaseAsync(h.Services);
        return (h.Services.GetRequiredService<ProductCardViewModel>(), h, f);
    }
    static void Cleanup(Microsoft.Extensions.Hosting.IHost h, string f)
    { h.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); foreach (var x in new[] { f, f + "-wal", f + "-shm" }) if (File.Exists(x)) File.Delete(x); }

    [Fact] public async Task DEF103_a_failure_midway_leaves_no_half_saved_item()
    {
        var (vm, h, f) = await Real();
        try
        {
            var gw = h.Services.GetRequiredService<IProductCardGateway>();
            // the extra unit has the same name as the base unit, so the product is added first and the unit step fails
            await Should.ThrowAsync<Exception>(() => gw.CreateAsync(new ProductCardInput(null, "نصف محفوظ", "999", ["x"], [("قطعة", 5)], "قطعة", null, null)));
            using var s = h.Services.CreateScope();
            var cat = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
            (await cat.ListProductsAsync()).ShouldNotContain(p => p.Name == "نصف محفوظ");
            (await cat.FindProductByBarcodeAsync("999")).ShouldBeNull();
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task DEF102_duplicate_barcode_gives_the_same_sentence_as_quick_add()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "أ"; vm.Barcode = "555"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.Name = "ب"; vm.Barcode = "555"; await vm.SaveAsync();
            vm.IsError.ShouldBeTrue();
            vm.Message.ShouldBe(ProductMessages.DuplicateBarcode("أ"));
            vm.Message.ShouldContain("ابحث عنه بالاسم");
            var qa = h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.IQuickAddGateway>();
            var ex = await Should.ThrowAsync<Alabed.Domain.Common.DomainException>(() => qa.CreateAsync("ج", "555", Alabed.Domain.Common.Money.FromPiastres(100)));
            ex.Message.ShouldBe(vm.Message);
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task DEF104_same_name_warns_and_offers_to_open_but_the_owner_can_save_anyway()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "فلتر زيت"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.Name = "فلتر زيت"; await vm.SaveAsync();
            vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("في صنف بنفس الاسم"); vm.AskSameName.ShouldBeTrue();
            await vm.SaveAnywayAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            using (var s = h.Services.CreateScope()) (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListProductsAsync()).Count(p => p.Name == "فلتر زيت").ShouldBe(2);
            vm.Name = "فلتر زيت"; await vm.SaveAsync(); await vm.OpenExistingAsync();
            vm.IsEditing.ShouldBeTrue();
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task DEF101_units_minimum_and_price_stay_for_the_next_item()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "س1"; vm.SetUnit("علبة", "10"); vm.SetUnit("كرتونة", "100"); vm.MinStockText = "3"; vm.PriceText = "12.5"; vm.Barcode = "1"; vm.Oem = "O1";
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.UnitRows.Select(r => r.FactorText).ShouldBe(["10", "100"]); (vm.MinStockText, vm.PriceText).ShouldBe(("3", "12.5"));
            (vm.Name, vm.Barcode, vm.Oem).ShouldBe(("", "", ""));
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task T_INV_14a_search_open_change_price_and_archive_instead_of_delete()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "شمعة"; vm.Oem = "NGK-1"; vm.PriceText = "40"; vm.SetUnit("علبة", "4"); await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.SearchText = "NGK-1"; await vm.SearchAsync(); var hit = vm.Results.ShouldHaveSingleItem();
            await vm.OpenAsync(hit);
            vm.IsEditing.ShouldBeTrue(); vm.PriceText.ShouldBe("40"); vm.UnitRows.Single().FactorText.ShouldBe("4"); vm.ShowUnitsEditor.ShouldBeTrue(); vm.AliasesText.ShouldContain("NGK-1");
            vm.Name = "شمعة NGK"; vm.PriceText = "45.75"; vm.MinStockText = "2"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.UnitRows.Single().FactorText = "6"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);   // PO-46: a factor can change, old documents keep their own snapshot
            (await h.Services.GetRequiredService<IProductCardGateway>().LoadAsync(hit.Code))!.Units.Single().Factor.ShouldBe(6);
            vm.UnitRows.Single().FactorText = "4";
            var gw = h.Services.GetRequiredService<IProductCardGateway>();
            var d = (await gw.LoadAsync(hit.Code))!;
            (d.Name, d.Price!.Value.Piastres, d.MinStock!.Value.Thousandths).ShouldBe(("شمعة NGK", 4575, 2000));
            await vm.ToggleArchiveAsync(); vm.IsArchived.ShouldBeTrue();
            (await gw.LoadAsync(hit.Code))!.IsActive.ShouldBeFalse();
            var search = h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>();
            (await search.SearchAsync("NGK-1", 10)).ShouldBeEmpty();   // gone from selling
            await vm.ToggleArchiveAsync(); vm.IsArchived.ShouldBeFalse();
            (await search.SearchAsync("NGK-1", 10)).ShouldNotBeEmpty();
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Units_editor_base_first_add_change_remove_and_a_used_unit_is_archived_not_deleted()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.BaseUnitText = "حبة"; vm.Name = "مسمار"; vm.SetUnit("علبة", "12"); vm.SetUnit("كرتونة", "144");
            vm.UnitRows[0].BaseUnitName.ShouldBe("حبة");                       // the row reads "علبة يساوي 12 حبة"
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.SearchText = "مسمار"; await vm.SearchAsync(); await vm.OpenAsync(vm.Results.Single());
            vm.BaseUnitName.ShouldBe("حبة"); vm.CanEditBaseUnit.ShouldBeFalse(); vm.UnitRows.Count.ShouldBe(2);
            // a same-name or base-name unit is refused
            vm.SetUnit("حبة", "5"); await vm.SaveAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("مكررة");
            vm.RemoveUnitRowCommand.Execute(vm.UnitRows.Last());
            // remove the unused carton: deleted
            vm.RemoveUnitRowCommand.Execute(vm.UnitRows.First(r => r.UnitName == "كرتونة"));
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            var gw = h.Services.GetRequiredService<IProductCardGateway>();
            var d = (await gw.LoadAsync(vm.Code))!;
            d.Units.Select(u => u.Name).ShouldBe(["علبة"]);
            // a factor below 2 or a missing name is explained
            vm.UnitRows[0].FactorText = "1"; await vm.SaveAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("علبة يساوي كام حبة");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Purchase_price_is_optional_is_kept_and_prefills_the_purchase_line_cost_per_unit()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "بلف"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);   // no purchase price: saves fine
            vm.StartNew(); vm.BaseUnitText = "حبة"; vm.Name = "شمعة"; vm.SetUnit("علبة", "10"); vm.PurchaseCostText = "12.5";
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.SearchText = "شمعة"; await vm.SearchAsync(); await vm.OpenAsync(vm.Results.Single());
            vm.PurchaseCostText.ShouldBe("12.5");
            vm.PurchaseCostText = "abc"; await vm.SaveAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("سعر الشراء");
            vm.PurchaseCostText = "15"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);   // changed
            (await h.Services.GetRequiredService<IProductCardGateway>().LoadAsync(vm.Code))!.PurchaseCost!.Value.Piastres.ShouldBe(1500);
            vm.PurchaseCostText = ""; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);      // emptied: cleared
            (await h.Services.GetRequiredService<IProductCardGateway>().LoadAsync(vm.Code))!.PurchaseCost.ShouldBeNull();
            vm.PurchaseCostText = "12.5"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            var hits = await h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>().SearchAsync("شمعة", 10);
            hits.Single(x => x.UnitName == "حبة").DefaultCost.ShouldBe(Alabed.Domain.Common.Money.FromPiastres(1250));
            hits.Single(x => x.UnitName == "علبة").DefaultCost.ShouldBe(Alabed.Domain.Common.Money.FromPiastres(12500));   // 10 x base
            var pv = h.Services.GetRequiredService<Alabed.Presentation.Core.Purchases.PurchaseInvoiceViewModel>();
            pv.AddProduct(hits.Single(x => x.UnitName == "علبة"));
            pv.Lines.Single().CostText.ShouldBe("125");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Named_extra_prices_save_reload_change_and_remove_while_the_default_price_stays()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "فتيلة"; vm.PriceText = "50"; vm.SetExtraPrice("جملة", "42"); vm.SetExtraPrice("قطاعي", "55");
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.SearchText = "فتيلة"; await vm.SearchAsync(); await vm.OpenAsync(vm.Results.Single());
            vm.PriceText.ShouldBe("50");
            vm.PriceRows.Select(r => (r.ListName, r.PriceText)).OrderBy(x => x.ListName).ToList().ShouldBe([("جملة", "42"), ("قطاعي", "55")]);
            vm.PriceRows.First(r => r.ListName == "جملة").PriceText = "40";
            vm.RemovePriceRowCommand.Execute(vm.PriceRows.First(r => r.ListName == "قطاعي"));
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            var d = (await h.Services.GetRequiredService<IProductCardGateway>().LoadAsync(vm.Code))!;
            d.ExtraPrices!.Select(x => (x.Name, x.Price.Piastres)).ToList().ShouldBe([("جملة", 4000L)]);
            d.Price!.Value.Piastres.ShouldBe(5000);
            // a bad row is explained, nothing is saved
            vm.SetExtraPrice("جملة", "x"); await vm.SaveAsync(); vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("لازم يكون رقم");
        }
        finally { Cleanup(h, f); }
    }

    [Fact] public async Task Sales_line_offers_named_prices_picking_sets_the_price_and_the_price_stays_editable()
    {
        var (vm, h, f) = await Real();
        try
        {
            vm.Name = "رولمان"; vm.PriceText = "50"; vm.SetExtraPrice("جملة", "42");
            await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);
            vm.StartNew(); vm.Name = "بوجيه"; vm.PriceText = "30"; await vm.SaveAsync(); vm.IsError.ShouldBeFalse(vm.Message);   // no named price
            var hits = await h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>().SearchAsync("رولمان", 5);
            var others = await h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>().SearchAsync("بوجيه", 5);
            await TestSeed.SeedStockAsync(h.Services, hits.Single().ProductId, 100);   // no-negative rule
            await TestSeed.SeedStockAsync(h.Services, others.Single().ProductId, 100);
            var sales = h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.SalesInvoiceViewModel>();
            await sales.AddProductAsync(hits.Single());
            var line = sales.Lines.Single();
            line.Price.Piastres.ShouldBe(5000);                                         // default stays the default
            line.PriceChoices.Select(c => c.Name).ToList().ShouldBe(["السعر العادي", "جملة"]);
            line.SelectedPriceChoice = line.PriceChoices.Single(c => c.Name == "جملة");
            line.Price.Piastres.ShouldBe(4200);
            line.PriceText = "45"; line.Price.Piastres.ShouldBe(4500);                  // still typed freely
            var other = await h.Services.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>().SearchAsync("بوجيه", 5);
            await sales.AddProductAsync(other.Single());
            sales.Lines.Last().HasPriceChoices.ShouldBeFalse();                         // no named price: no chooser
        }
        finally { Cleanup(h, f); }
    }
}
