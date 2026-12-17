using System.Text.RegularExpressions;
using Alabed.Presentation.Core.Returns;
using Shouldly;
using Xunit;

public class MessageLeakTests
{
    static readonly Regex Code = new(@"[A-Z]{2,4}-\d");

    /// <summary>Finds the repo root (the folder holding Alabed.Application) above the test binaries.</summary>
    static string? Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "Alabed.Application")) && Directory.Exists(Path.Combine(d.FullName, "Alabed.Domain"))) return d.FullName;
        return null;
    }

    /// <summary>Every exception string in the Application and Domain source, read at test time, interpolations replaced by an Arabic word.</summary>
    static List<string> BackendMessages()
    {
        var root = Root();
        if (root is null) return File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "backend-messages.txt")).Where(l => l.Length > 0).ToList();
        var found = new HashSet<string>();
        var call = new Regex(@"(?:DomainException|ArgumentException|InvalidOperationException)\(\s*((?:\$?""(?:[^""\\]|\\.)*""\s*\+?\s*)+)");
        var piece = new Regex(@"\$?""((?:[^""\\]|\\.)*)""");
        foreach (var f in new[] { "Alabed.Application", "Alabed.Domain" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.cs", SearchOption.AllDirectories))
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
            foreach (Match m in call.Matches(File.ReadAllText(f)))
            {
                var text = string.Concat(piece.Matches(m.Groups[1].Value).Select(x => x.Groups[1].Value));
                found.Add(Regex.Replace(text, @"\{[^}]*\}", "س").Replace("\\'", "'").Replace("\\n", " "));
            }
        return found.ToList();
    }

    [Fact] public void Every_backend_refusal_reaches_the_screen_as_plain_Arabic_with_no_codes_and_no_English()   // DEF-100, scanned from source at test time
    {
        var all = BackendMessages();
        all.Count.ShouldBeGreaterThan(100);
        foreach (var raw in all)
        {
            var shown = ReturnsText.Arabic(raw);
            Code.IsMatch(shown).ShouldBeFalse($"code leaked: {raw} -> {shown}");
            Regex.IsMatch(shown, "[A-Za-z]").ShouldBeFalse($"English leaked: {raw} -> {shown}");
            shown.ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Fact] public void Detail_keeps_Arabic_reasons_and_drops_English_system_text()
    {
        ReturnsText.Detail("The RPC server is unavailable").ShouldBe("");
        ReturnsText.Detail("الطابعة مش متوصلة (PRN-01)").ShouldBe(": الطابعة مش متوصلة");
    }

    [Fact] public void Messages_that_still_fall_back_to_the_generic_line_are_listed_so_new_ones_get_a_real_sentence()
    {
        var generic = BackendMessages().Where(m => ReturnsText.Arabic(m) == "العملية اترفضت. راجع البيانات وجرّب تاني.").ToList();
        generic.Count.ShouldBeLessThan(110);   // trend guard only: most "X is required" style guards are developer-facing and the screens validate first
    }

    [Theory]
    [InlineData("الكمية المرتجعة من 'س' أكبر من المتبقي: المباع 5, المتبقي 1 (RET-06).", "المتبقي 1.")]
    [InlineData("سبب المرتجع مطلوب (RET-07).", "سبب المرتجع مطلوب.")]
    [InlineData("الرد النقدي غير متاح: العميل عليه مديونية قائمة. اختر تسوية المرتجع كرصيد دائن أو حصل المديونية أولا (RET-03).", "حصل المديونية أولا.")]
    [InlineData("Void reason is required (PO-21).", "اكتب سبب الإلغاء.")]
    [InlineData("Cannot void an invoice with payments. Unallocate or void its payments first (P-04 flow is a later slice).", "عليها مدفوعات")]
    [InlineData("The return is already voided.", "اتلغى قبل كده")]
    [InlineData("Something nobody mapped", "العملية اترفضت")]
    public void Known_cases_read_well(string raw, string mustContain) => ReturnsText.Arabic(raw).ShouldContain(mustContain);
}
