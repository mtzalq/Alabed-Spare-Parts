using System.Xml.Linq;
using Shouldly;
using Xunit;

/// Header and cell of one column type must use the same alignment property and value, from one shared place. UNVERIFIED visually until a Windows run.
public class DataGridAlignmentLintTests
{
    static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (d is not null && !File.Exists(Path.Combine(d.FullName, "Alabed.slnx"))) d = d.Parent; return d!.FullName; }
    static string? Setter(XElement style, string prop) => style.Elements(P + "Setter").FirstOrDefault(x => (string?)x.Attribute("Property") == prop)?.Attribute("Value")?.Value;

    [Fact]
    public void Number_header_and_number_cell_use_the_same_alignment_value_and_text_header_matches_text_cell()
    {
        var ctrl = XDocument.Load(Path.Combine(Root(), "Alabed.Presentation", "Themes", "Controls.xaml"));
        var styles = ctrl.Descendants(P + "Style").ToList();
        var numCell = styles.Single(s => (string?)s.Attribute(X + "Key") == "NumCell");
        var numHeader = styles.Single(s => (string?)s.Attribute(X + "Key") == "NumHeader");
        Setter(numHeader, "HorizontalContentAlignment").ShouldBe(Setter(numCell, "HorizontalAlignment"));   // number: same side
        var baseHeader = styles.Single(s => (string?)s.Attribute(X + "Key") == "AlabedColumnHeader");
        ((string?)numHeader.Attribute("BasedOn")).ShouldContain("AlabedColumnHeader");   // a column HeaderStyle keeps the grid header look
        Setter(baseHeader, "HorizontalContentAlignment").ShouldBe("Left");                                  // text header: start side, like a text cell (default Left)
    }

    [Fact]
    public void Every_number_column_uses_the_number_header_and_no_text_column_does()
    {
        var bad = new List<string>();
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "Alabed.Presentation", "Views"), "*.xaml"))
            foreach (var c in XDocument.Load(f).Descendants(P + "DataGridTextColumn"))
            {
                var num = ((string?)c.Attribute("ElementStyle") ?? "").Contains("NumCell");
                var hdr = ((string?)c.Attribute("HeaderStyle") ?? "").Contains("NumHeader");
                if (num != hdr) bad.Add($"{Path.GetFileName(f)}: column '{(string?)c.Attribute("Header")}' cell/header alignment differ");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Price_and_cost_cells_on_invoice_lines_are_always_editable()   // owner: the price can always be typed on the line, a saved item price is only a default
    {
        var bad = new List<string>();
        foreach (var (file, header) in new[] { ("SalesInvoiceView.xaml", "السعر"), ("PurchaseInvoiceView.xaml", "سعر الشراء") })
        {
            var doc = XDocument.Load(Path.Combine(Root(), "Alabed.Presentation", "Views", file));
            var col = doc.Descendants(P + "DataGridTextColumn").Single(c => (string?)c.Attribute("Header") == header);
            if ((string?)col.Attribute("IsReadOnly") == "True") bad.Add($"{file}: '{header}' is read-only");
            if (!((string?)col.Attribute("Binding") ?? "").Contains("Mode=TwoWay")) bad.Add($"{file}: '{header}' is not two-way");
            var grid = col.Ancestors(P + "DataGrid").First();
            if ((string?)grid.Attribute("IsReadOnly") == "True") bad.Add($"{file}: the line grid is read-only");
        }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Date_and_time_formats_live_in_AppFormat_only()   // owner: one date format, 12-hour clock, Latin digits, from one shared place
    {
        var bad = new List<string>();
        foreach (var dir in new[] { "Alabed.Presentation.Core", "Alabed.Composition", "Alabed.Presentation" })
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), dir), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/") && !f.EndsWith("AppFormat.cs")))
            {
                var t = File.ReadAllText(f);
                foreach (var lit in new[] { "\"dd/MM/yyyy\"", "\"HH:mm\"", "\"HH:mm:ss\"", "\"yyyy-MM-dd HH:mm\"" })
                    if (t.Contains(lit)) bad.Add($"{Path.GetFileName(f)} uses {lit}");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void No_date_is_typed_into_a_text_box_only_the_date_field_picker_is_used()   // owner: picker only
    {
        var bad = new List<string>();
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "Alabed.Presentation", "Views"), "*.xaml"))
            foreach (var tb in XDocument.Load(f).Descendants(P + "TextBox"))
            {
                var t = (string?)tb.Attribute("Text") ?? "";
                if (System.Text.RegularExpressions.Regex.IsMatch(t, @"Binding (DateText|DueDateText|FromText|ToText|FirstDueText)\b")) bad.Add($"{Path.GetFileName(f)}: {t}");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Theory]
    [InlineData("29/11/2026", true)] [InlineData("٢٩/١١/٢٠٢٦", true)] [InlineData("2026-11-29", false)] [InlineData("", false)] [InlineData("31/02/2026", false)]
    public void Date_text_parses_only_in_the_one_app_format(string text, bool ok)
    {
        Alabed.Presentation.Core.Common.AppFormat.TryParseDate(text, out var d).ShouldBe(ok);
        if (ok) Alabed.Presentation.Core.Common.AppFormat.Date(d).ShouldBe("29/11/2026");
    }

    [Theory]
    [InlineData(0, 5, "12:05 ص")] [InlineData(9, 0, "9:00 ص")] [InlineData(12, 0, "12:00 م")] [InlineData(14, 30, "2:30 م")] [InlineData(23, 59, "11:59 م")]
    public void Time_shows_on_a_12_hour_clock_and_reads_back(int h, int m, string shown)
    {
        var t = new TimeOnly(h, m);
        Alabed.Presentation.Core.Common.AppFormat.Time(t).ShouldBe(shown);
        Alabed.Presentation.Core.Common.AppFormat.TryParseTime(shown, out var back).ShouldBeTrue();
        back.ShouldBe(t);
        Alabed.Presentation.Core.Common.AppFormat.TryParseTime("14:30", out _).ShouldBeFalse();   // 24h text is refused
    }
}
