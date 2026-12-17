using System.Text.RegularExpressions;
using Alabed.Presentation.Core;
using Shouldly;
using Xunit;

public class ShellTests
{
    [Fact] public void Starts_on_home() => new ShellViewModel().Current.ShouldBe(NavCatalog.Home);

    [Fact] public void Alt_digit_actions_navigate()
    {
        var vm = new ShellViewModel();
        vm.Execute("nav:sales").ShouldBeTrue();
        vm.Current.ShouldBe(NavCatalog.Sales);
        ((PlaceholderViewModel)vm.CurrentScreen!).Key.ShouldBe("sales");
    }

    [Fact] public void More_opens_closes_and_never_replaces_the_screen()
    {
        var vm = new ShellViewModel();
        vm.Execute("nav:more"); vm.IsMoreOpen.ShouldBeTrue();
        vm.Current.ShouldBe(NavCatalog.Home);
        vm.Execute("nav:more"); vm.IsMoreOpen.ShouldBeFalse();
    }

    [Fact] public void Logout_raises_callback_and_keeps_screen()
    {
        var vm = new ShellViewModel(); var called = false; vm.LogoutRequested = () => called = true;
        vm.NavigateCommand.Execute(NavCatalog.Logout); called.ShouldBeTrue(); vm.Current.ShouldBe(NavCatalog.Home);
    }

    [Fact] public void Non_navigation_keys_are_raised_to_the_screen()
    {
        var vm = new ShellViewModel(); string? got = null; vm.ActionRaised += a => got = a;
        vm.Execute("save-post").ShouldBeTrue(); got.ShouldBe("save-post");
    }

    [Fact] public void Unknown_action_is_unhandled() => new ShellViewModel().Execute("nope").ShouldBeFalse();

    [Fact] public void Key_table_has_no_conflicts() => KeyBindingTable.FindConflicts(KeyBindingTable.All).ShouldBeEmpty();

    [Fact] public void Key_table_matches_canonical_F_keys()
    {
        string K(string id) => KeyBindingTable.All.Single(b => b.ActionId == id).KeyName;
        K("help").ShouldBe("F1"); K("save-post").ShouldBe("F9"); K("print").ShouldBe("F10");
        K("void-document").ShouldBe("F11"); K("reprint").ShouldBe("F12"); K("pick-customer").ShouldBe("F7");
        K("pay-cash").ShouldBe("F8"); K("quick-new-item").ShouldBe("F6");
    }

    [Fact] public void Eight_alt_digits_cover_tabs_and_more()
    {
        var nav = KeyBindingTable.All.Where(b => b.Modifiers == Mods.Alt).Select(b => b.KeyName).OrderBy(x => x).ToArray();
        nav.ShouldBe(Enumerable.Range(1, 8).Select(i => "D" + i).ToArray());
    }

    [Fact] public void Help_and_logout_live_in_more_only()
    {
        NavCatalog.MoreItems.ShouldContain(NavCatalog.Help); NavCatalog.MoreItems.ShouldContain(NavCatalog.Logout);
        NavCatalog.Tabs.ShouldNotContain(NavCatalog.Help); NavCatalog.Tabs.ShouldNotContain(NavCatalog.Logout);
    }

    // PO-23 / PO-28 #4: white-on-color elements >= 4.5:1, read from the real XAML token file.
    [Theory]
    [InlineData("Modern")] [InlineData("Daftar")] [InlineData("Jeans")] [InlineData("Zogag")] [InlineData("Kohly")]
    public void Skin_contrast_rules(string skin)
    {
        var x = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Themes", $"Tokens.{skin}.xaml"));
        C("#FFFFFF", Col(x, "Primary")).ShouldBeGreaterThanOrEqualTo(4.5);
        if (skin != "Zogag") C("#FFFFFF", Col(x, "NavBg")).ShouldBeGreaterThanOrEqualTo(4.5); // Zogag nav is a light frosted pill: text-on-pill checked below
        C(Col(x, "NavText"), Col(x, "NavBg")).ShouldBeGreaterThanOrEqualTo(4.5);
        C(Col(x, "GridHeaderText"), Col(x, "GridHeaderBg")).ShouldBeGreaterThanOrEqualTo(4.5);
        C("#FFFFFF", Col(x, "Danger")).ShouldBeGreaterThanOrEqualTo(4.5);
        C(Col(x, "Ink"), Col(x, "Card")).ShouldBeGreaterThanOrEqualTo(4.5);
        C(Col(x, "Mut"), Col(x, "Card")).ShouldBeGreaterThanOrEqualTo(4.5); // muted secondary text, reported separately
    }

    [Fact] public void All_skins_define_the_same_core_keys()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Themes");
        var sets = new[] { "Modern", "Daftar", "Jeans", "Zogag", "Kohly" }.ToDictionary(n => n,
            n => Regex.Matches(File.ReadAllText(Path.Combine(dir, $"Tokens.{n}.xaml")), "x:Key=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet());
        foreach (var (n, k) in sets) sets["Daftar"].Except(k).ShouldBeEmpty($"{n} misses keys the default skin has");
    }

    static string Col(string xaml, string key) =>
        Regex.Match(xaml, $"x:Key=\"{key}(?:Color)?\"[^>]*?(?:Color=\"|>)#(?:[0-9A-Fa-f]{{2}})?([0-9A-Fa-f]{{6}})").Groups[1].Value is { Length: 6 } h ? "#" + h : "";
    static double Lum(string h) { double F(int i) { var v = Convert.ToInt32(h.Substring(i, 2), 16) / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); } return 0.2126 * F(1) + 0.7152 * F(3) + 0.0722 * F(5); }
    static double C(string a, string b) { var (x, y) = (Lum(a), Lum(b)); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
}

public class ActiveTabTests
{
    [Fact] public void Exactly_one_tab_is_active_and_follows_navigation()
    {
        var vm = new ShellViewModel();
        vm.Tabs.Count(t => t.IsActive).ShouldBe(1);
        vm.Tabs.Single(t => t.IsActive).Item.ShouldBe(NavCatalog.Home);
        vm.Execute("nav:reports");
        vm.Tabs.Single(t => t.IsActive).Item.ShouldBe(NavCatalog.Reports);
    }

    [Fact] public void Tab_command_accepts_the_tab_view_model()
    {
        var vm = new ShellViewModel();
        vm.NavigateCommand.Execute(vm.Tabs.First(t => t.Item == NavCatalog.Sales));
        vm.Current.ShouldBe(NavCatalog.Sales);
    }
}

public class HelpSheetTests
{
    [Fact] public void Sheet_is_generated_from_the_key_table_so_an_edit_shows_up_without_manual_changes()   // T-SAL-23a
    {
        var rows = Alabed.Presentation.Core.Help.ShortcutSheet.Rows();
        rows.ShouldContain(r => r.Key == "F9" && r.Title == "حفظ وترحيل");
        rows.ShouldContain(r => r.Key == "Ctrl+F"); rows.ShouldContain(r => r.Key == "Alt+1"); rows.ShouldContain(r => r.Key == "Enter");
        var edited = Alabed.Presentation.Core.KeyBindingTable.All.Select(b => b.ActionId == "save-post" ? b with { KeyName = "F8", TitleAr = "ترحيل" } : b);
        Alabed.Presentation.Core.Help.ShortcutSheet.Rows(edited).ShouldContain(r => r.Key == "F8" && r.Title == "ترحيل");
    }

    [Fact] public void F1_opens_the_help_screen_and_print_sends_every_row_to_the_printer()
    {
        var p = new FakePrinter();
        var shell = new Alabed.Presentation.Core.ShellViewModel(i => i.Key == "help" ? new Alabed.Presentation.Core.Help.HelpViewModel(p, () => "محل") : new Alabed.Presentation.Core.PlaceholderViewModel(i));
        shell.Execute("help").ShouldBeTrue();
        var vm = shell.CurrentScreen.ShouldBeOfType<Alabed.Presentation.Core.Help.HelpViewModel>();
        vm.Print();
        p.Count.ShouldBe(Alabed.Presentation.Core.KeyBindingTable.All.Count); p.Shop.ShouldBe("محل");
    }
    sealed class FakePrinter : Alabed.Presentation.Core.Help.IHelpPrinter
    { public int Count; public string Shop = ""; public void PrintShortcutSheet(IReadOnlyList<Alabed.Presentation.Core.Help.ShortcutRow> r, string s) { Count = r.Count; Shop = s; } }
}
