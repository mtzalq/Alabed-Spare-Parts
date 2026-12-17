using Shouldly;
using Xunit;

/// The mandatory-stock rule needs visible guidance (owner + supervisor, Nov 30): adding a product alone
/// does not add stock; a purchase or an opening stock count is needed before selling. This lint proves
/// the guidance stays in the first-run window and on the product card. Text lives in XAML (view layer),
/// so the regression reads the views; runtime visibility is UNVERIFIED until a Windows run.
public class StockGuidanceLintTests
{
    static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (d is not null && !File.Exists(Path.Combine(d.FullName, "Alabed.slnx"))) d = d.Parent; return d!.FullName; }

    [Fact]
    public void First_run_window_explains_that_a_product_alone_adds_no_stock()
    {
        var xaml = File.ReadAllText(Path.Combine(Root(), "Alabed.Presentation", "Views", "FirstRunWindow.xaml"));
        xaml.ShouldContain("إضافة صنف لوحده مش بتنزّل رصيد");
        xaml.ShouldContain("جرد افتتاحي");
    }

    [Fact]
    public void Product_card_explains_that_saving_adds_no_stock()
    {
        var xaml = File.ReadAllText(Path.Combine(Root(), "Alabed.Presentation", "Views", "ProductCardView.xaml"));
        xaml.ShouldContain("حفظ الصنف مش بينزّل رصيد");
        xaml.ShouldContain("فاتورة شراء أو جرد افتتاحي");
    }
}
