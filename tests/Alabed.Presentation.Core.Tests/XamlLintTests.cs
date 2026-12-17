using System.Text.RegularExpressions;
using System.Xml.Linq;
using Shouldly;
using Xunit;

/// XAML lint (compile-free): catches the layout problems the owner keeps reporting (overlapping buttons,
/// unaligned table columns) from the XAML text, since WPF cannot be rendered on the build box.
/// It does NOT replace a screenshot on Windows. Read-only: it never changes the views.
public class XamlLintTests
{
    static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Alabed.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Alabed.slnx not found above " + AppContext.BaseDirectory);
    }
    static IEnumerable<(string Name, XDocument Doc)> Xamls(string sub) =>
        Directory.GetFiles(Path.Combine(Root(), "Alabed.Presentation", sub), "*.xaml")
            .Select(f => (Path.GetFileName(f), XDocument.Load(f)));
    static IEnumerable<(string Name, XDocument Doc)> Views() => Xamls("Views");
    static string? A(XElement e, XName n) => e.Attribute(n)?.Value;
    static int Num(XElement e, XName n) => int.TryParse(A(e, n), out var v) ? v : 0;

    [Fact]
    public void Every_datagrid_column_has_an_explicit_width_and_autogenerate_is_off()
    {
        var bad = new List<string>();
        foreach (var (name, doc) in Views())
            foreach (var g in doc.Descendants(P + "DataGrid"))
            {
                if (!string.Equals(A(g, "AutoGenerateColumns"), "False", StringComparison.OrdinalIgnoreCase) && !(A(g, "Style") ?? "").Contains("AlabedGrid") && g.Descendants().Any(e => e.Name.LocalName.EndsWith("Column")))
                    bad.Add($"{name}: DataGrid {A(g, "Name") ?? A(g, X + "Name")} must set AutoGenerateColumns=False");
                foreach (var c in g.Descendants().Where(e => e.Name.LocalName.EndsWith("Column") && e.Name.LocalName.StartsWith("DataGrid") && e.Name.LocalName != "DataGridColumn"))
                    if (A(c, "Width") is null) bad.Add($"{name}: column '{A(c, "Header")}' has no Width");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Fixed_column_widths_leave_room_for_a_star_column_inside_the_minimum_window()
    {
        var bad = new List<string>();
        foreach (var (name, doc) in Views())
            foreach (var g in doc.Descendants(P + "DataGrid"))
            {
                var cols = g.Descendants().Where(e => e.Name.LocalName.StartsWith("DataGrid") && e.Name.LocalName.EndsWith("Column") && e.Name.LocalName != "DataGridColumn").ToList();
                if (cols.Count == 0) continue;
                var fixedSum = cols.Select(c => A(c, "Width")).Where(w => w is not null && double.TryParse(w, out _)).Sum(w => double.Parse(w!));
                if (fixedSum > 760) bad.Add($"{name}: fixed columns total {fixedSum}px, too wide for a 1000px window with the side menu");
                var stars = cols.Count(c => A(c, "Width") is { } w && w.Contains('*'));
                if (stars == 0 && cols.Count > 3) bad.Add($"{name}: no star column, the table will not fill its space");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Number_columns_use_one_shared_style_and_the_header_alignment_is_set_explicitly()
    {
        // Cells of number columns are right-aligned by NumCell; the shared header style must say how headers align too,
        // otherwise header text and the number below it drift apart.
        var ctrl = XDocument.Load(Path.Combine(Root(), "Alabed.Presentation", "Themes", "Controls.xaml"));
        var header = ctrl.Descendants(P + "Style").FirstOrDefault(s => A(s, "TargetType") == "DataGridColumnHeader");
        header.ShouldNotBeNull();
        header!.Descendants(P + "Setter").Any(s => A(s, "Property") == "HorizontalContentAlignment").ShouldBeTrue(
            "DataGridColumnHeader style has no HorizontalContentAlignment: header and cell alignment are not tied together");
        var defs = Views().SelectMany(v => v.Doc.Descendants(P + "Style").Where(s => A(s, X + "Key") == "NumCell")
            .Select(s => (v.Name, Sig: string.Concat(s.Descendants(P + "Setter").Select(x => A(x, "Property") + "=" + A(x, "Value") + ";").OrderBy(z => z))))).ToList();
        defs.Select(d => d.Sig).Distinct().Count().ShouldBeLessThanOrEqualTo(1, "NumCell is defined differently in: " + string.Join(", ", defs.Select(d => d.Name)));
    }

    [Fact]
    public void No_two_buttons_share_the_same_grid_cell_unless_visibility_switches_them()
    {
        var bad = new List<string>();
        foreach (var (name, doc) in Views())
            foreach (var grid in doc.Descendants(P + "Grid"))
            {
                var buttons = grid.Elements(P + "Button").ToList();
                foreach (var grp in buttons.GroupBy(b => (Num(b, "Grid.Row"), Num(b, "Grid.Column"))).Where(g => g.Count() > 1))
                    if (grp.Any(b => A(b, "Visibility") is null))
                        bad.Add($"{name}: {grp.Count()} buttons on one Grid cell {grp.Key} (e.g. '{A(grp.First(), "Content")}')");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Button_rows_wrap_instead_of_running_off_the_screen()
    {
        var bad = new List<string>();
        foreach (var (name, doc) in Views())
            foreach (var sp in doc.Descendants(P + "StackPanel").Where(s => A(s, "Orientation") == "Horizontal"))
            {
                var n = sp.Elements(P + "Button").Count();
                if (n >= 4) bad.Add($"{name}: horizontal StackPanel with {n} buttons, use WrapPanel (it cannot wrap and buttons get cut or overlap)");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Buttons_in_a_row_are_spaced()
    {
        var bad = new List<string>();
        foreach (var (name, doc) in Views())
            foreach (var panel in doc.Descendants().Where(e => e.Name == P + "WrapPanel" || (e.Name == P + "StackPanel" && A(e, "Orientation") == "Horizontal")))
            {
                var btns = panel.Elements(P + "Button").ToList();
                if (btns.Count < 2) continue;
                // spacing can come from Margin on the buttons (all but the first) or from a shared style
                var unspaced = btns.Skip(1).Where(b => A(b, "Margin") is null && A(b, "Style") is null).ToList();
                if (unspaced.Count > 0) bad.Add($"{name}: {unspaced.Count} button(s) in a row with no Margin or Style (touching neighbours), first '{A(unspaced[0], "Content")}'");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }

    [Fact]
    public void Every_window_has_a_minimum_size()
    {
        var bad = new List<string>();
        foreach (var (name, doc) in Views().Concat(Xamls("")))
            if (doc.Root!.Name == P + "Window" && (A(doc.Root, "MinWidth") is null || A(doc.Root, "MinHeight") is null) && A(doc.Root, "SizeToContent") is null && A(doc.Root, "ResizeMode") != "NoResize")
                bad.Add(name);
        bad.ShouldBeEmpty("Windows without MinWidth/MinHeight: " + string.Join(", ", bad));
    }

    [Fact]
    public void No_invented_example_hints_and_no_developer_codes_in_screen_text()
    {
        var bad = new List<string>();
        var text = new Regex("^(Text|Content|Header|ToolTip|Title|Watermark|PlaceholderText)$");
        foreach (var (name, doc) in Views().Concat(Xamls("")))
            foreach (var e in doc.Descendants())
                foreach (var a in e.Attributes().Where(a => text.IsMatch(a.Name.LocalName) && !a.Value.StartsWith("{")))
                {
                    if (Regex.IsMatch(a.Value, @"\b(PO|DEF|GEN|SAL|RET|PAY|INV|SYS|RPT|T)-\d")) bad.Add($"{name}: developer code in '{a.Value}'");
                    if (a.Value.Contains("زيت") && Regex.IsMatch(a.Value, "(مثلا|مثال|زي|إضافة صنف|اضافة صنف)")) bad.Add($"{name}: invented example in '{a.Value}'");
                    if (Regex.IsMatch(a.Value, @"\b20\d\d\b") && !a.Value.Contains("يوم/شهر/سنة") && Regex.IsMatch(a.Value, @"\d{1,2}/\d{1,2}/20\d\d")) bad.Add($"{name}: hard-coded date in '{a.Value}'");
                }
        // same guard on view-model strings (Presentation.Core): hint text must not carry made-up items or codes
        foreach (var f in Directory.GetFiles(Path.Combine(Root(), "Alabed.Presentation.Core"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
            foreach (var m in Regex.Matches(File.ReadAllText(f), "\"([^\"\\\\]*[\\u0600-\\u06FF][^\"\\\\]*)\"").Cast<Match>())
            {
                var s = m.Groups[1].Value;
                if (Regex.IsMatch(s, @"\b(PO|DEF)-\d")) bad.Add($"{Path.GetFileName(f)}: developer code in '{s}'");
                if (s.Contains("اضافة صنف جديد زيت") || s.Contains("إضافة صنف جديد زيت")) bad.Add($"{Path.GetFileName(f)}: invented hint '{s}'");
            }
        bad.ShouldBeEmpty(string.Join("\n", bad));
    }
}
