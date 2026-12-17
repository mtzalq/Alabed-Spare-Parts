using System.Text;

namespace Alabed.Printing;

/// <summary>Currency wording for the amount in words. The names come from settings (PO-22); the default is the Egyptian pound.</summary>
public sealed record CurrencyWording(
    string One, string Two, string Plural, string Many,
    string SubOne, string SubTwo, string SubPlural, string SubMany,
    string? Genitive = null, string? SubGenitive = null)
{
    /// <summary>Used when the last number part is a round hundred/thousand (100, 1000, 2100): singular genitive.</summary>
    public string GenitiveForm => Genitive ?? Many;
    public string SubGenitiveForm => SubGenitive ?? SubMany;

    public static readonly CurrencyWording EgyptianPound = new(
        "جنيه مصري واحد", "جنيهان مصريان", "جنيهات مصرية", "جنيها مصريا",
        "قرش واحد", "قرشان", "قروش", "قرشا", "جنيه مصري", "قرش");

    /// <summary>A custom currency name from settings: the same name is used for every count (no grammar forms).</summary>
    public static CurrencyWording FromName(string name, string subName) => new(name, name, name, name, subName, subName, subName, subName);
}

/// <summary>PO-22 / PRN-09: "فقط وقدره: ... لا غير". Works on integer piastres, never on a decimal.</summary>
public static class Tafqeet
{
    private static readonly string[] Ones = ["", "واحد", "اثنان", "ثلاثة", "أربعة", "خمسة", "ستة", "سبعة", "ثمانية", "تسعة", "عشرة"];
    private static readonly string[] Teens = ["", "أحد عشر", "اثنا عشر", "ثلاثة عشر", "أربعة عشر", "خمسة عشر", "ستة عشر", "سبعة عشر", "ثمانية عشر", "تسعة عشر"];
    private static readonly string[] Tens = ["", "", "عشرون", "ثلاثون", "أربعون", "خمسون", "ستون", "سبعون", "ثمانون", "تسعون"];
    private static readonly string[] Hundreds = ["", "مائة", "مائتان", "ثلاثمائة", "أربعمائة", "خمسمائة", "ستمائة", "سبعمائة", "ثمانمائة", "تسعمائة"];

    public static string Amount(long piastres, CurrencyWording? currency = null)
    {
        currency ??= CurrencyWording.EgyptianPound;
        if (piastres < 0) piastres = -piastres;
        var pounds = piastres / 100;
        var sub = (int)(piastres % 100);

        var parts = new List<string>();
        if (pounds > 0 || sub == 0) parts.Add(Counted(pounds, currency.One, currency.Two, currency.Plural, currency.Many, currency.GenitiveForm));
        if (sub > 0) parts.Add(Counted(sub, currency.SubOne, currency.SubTwo, currency.SubPlural, currency.SubMany, currency.SubGenitiveForm));
        return "فقط وقدره: " + string.Join(" و", parts) + " لا غير";
    }

    private static string Counted(long n, string one, string two, string plural, string many, string genitive)
    {
        if (n == 0) return "صفر " + genitive;
        if (n == 1) return one;
        if (n == 2) return two;
        // Counted-noun form follows the last number part: ...00 genitive singular, 3-10 plural, otherwise accusative singular.
        var last = n % 100;
        if (last == 0)
        {
            // Exactly 200 / 2000 / 2,000,000 drop the dual ending before the counted noun (construct state).
            var construct = n switch { 200 => "مائتا", 2000 => "ألفا", 2_000_000 => "مليونا", 2_000_000_000 => "مليارا", _ => null };
            if (construct is not null) return $"{construct} {genitive}";
            return $"{Words(n)} {genitive}";
        }
        return last is >= 3 and <= 10 ? $"{Words(n)} {plural}" : $"{Words(n)} {many}";
    }

    /// <summary>The integer in Arabic words, 0 to 999,999,999,999.</summary>
    public static string Words(long n)
    {
        if (n == 0) return "صفر";
        var groups = new List<string>();
        void Add(long value, string one, string two, string plural, string many)
        {
            if (value == 0) return;
            if (value == 1) groups.Add(one);
            else if (value == 2) groups.Add(two);
            else if (value <= 10) groups.Add($"{Below1000(value)} {plural}");
            else if (value % 100 == 0 && value / 100 == 2) groups.Add($"مائتا {one}");
            else groups.Add($"{Below1000(value)} {many}");
        }
        Add(n / 1_000_000_000 % 1000, "مليار", "ملياران", "مليارات", "مليارا");
        Add(n / 1_000_000 % 1000, "مليون", "مليونان", "ملايين", "مليونا");
        Add(n / 1000 % 1000, "ألف", "ألفان", "آلاف", "ألف");
        var rest = n % 1000;
        if (rest > 0) groups.Add(Below1000(rest));
        return string.Join(" و", groups);
    }

    private static string Below1000(long n)
    {
        var sb = new List<string>();
        var h = (int)(n / 100); var r = (int)(n % 100);
        if (h > 0) sb.Add(Hundreds[h]);
        if (r == 0) { }
        else if (r <= 10) sb.Add(Ones[r]);
        else if (r < 20) sb.Add(Teens[r - 10]);
        else
        {
            var t = r / 10; var o = r % 10;
            sb.Add(o == 0 ? Tens[t] : $"{Ones[o]} و{Tens[t]}");
        }
        return string.Join(" و", sb);
    }
}
