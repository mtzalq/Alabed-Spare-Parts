namespace Alabed.Presentation.Core;

[Flags] public enum Mods { None = 0, Alt = 1, Ctrl = 2, Shift = 4 }

/// <summary>
/// One row of the canonical key table (design tokens v2 s7, owner of PO-12 = UI lane).
/// KeyName is a WPF System.Windows.Input.Key name. Global=false means the key is handled by
/// the focused control (Enter/Esc/Insert) or by the line-entry parser (3*100, 2علبة), not by a window binding.
/// </summary>
public sealed record KeyBinding(string ActionId, string TitleAr, string KeyName, Mods Modifiers, bool Global = true);

public static class KeyBindingTable
{
    public static readonly IReadOnlyList<KeyBinding> All = Build();

    private static IReadOnlyList<KeyBinding> Build()
    {
        var l = new List<KeyBinding>
        {
            new("help",            "مساعدة الشاشة وورقة الاختصارات", "F1",  Mods.None),
            new("new-sale",        "فاتورة بيع جديدة",              "F2",  Mods.None),
            new("new-purchase",    "فاتورة شراء جديدة",             "F3",  Mods.None),
            new("receipt-voucher", "سند قبض",                       "F4",  Mods.None),
            new("payment-voucher", "سند صرف",                       "F5",  Mods.None),
            new("quick-new-item",  "صنف جديد سريع",                 "F6",  Mods.None),
            new("pick-customer",   "اختيار/بحث عميل",               "F7",  Mods.None),
            new("pay-cash",        "دفع / نقد مستلم",               "F8",  Mods.None),
            new("save-post",       "حفظ وترحيل",                    "F9",  Mods.None),
            new("print",           "طباعة",                         "F10", Mods.None),
            new("void-document",   "إلغاء/عكس المستند",             "F11", Mods.None),
            new("reprint",         "إعادة طباعة",                   "F12", Mods.None),
            new("quick-search",    "بحث سريع",                      "F",   Mods.Ctrl),
            new("cancel",          "تراجع/إغلاق منبثق",             "Escape", Mods.None, Global: false),
            new("confirm-next",    "تأكيد/الحقل التالي",            "Return", Mods.None, Global: false),
            new("grid-new-line",   "سطر جديد في الجريد",            "Insert", Mods.None, Global: false),
        };
        foreach (var n in NavCatalog.Tabs) l.Add(new($"nav:{n.Key}", n.TitleAr, "D" + n.AltDigit, Mods.Alt));
        l.Add(new("nav:more", NavCatalog.MoreTab.TitleAr, "D" + NavCatalog.MoreTab.AltDigit, Mods.Alt));
        return l;
    }

    public static IEnumerable<string> FindConflicts(IEnumerable<KeyBinding> table) =>
        table.GroupBy(b => (b.KeyName, b.Modifiers)).Where(g => g.Count() > 1)
             .Select(g => $"{g.Key.Modifiers}+{g.Key.KeyName}: " + string.Join(", ", g.Select(x => x.ActionId)));
}
