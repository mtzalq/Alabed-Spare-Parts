namespace Alabed.Presentation.Core;

/// <summary>One destination in the bottom navigation. AltDigit = Alt+N (PO-42 #50, design tokens v2 s7).</summary>
public sealed record NavItem(string Key, string TitleAr, int? AltDigit = null);

/// <summary>Tabs per design tokens v2 s6. "More" holds help and logout (PO-13 amended).</summary>
public static class NavCatalog
{
    public static readonly NavItem Home      = new("home",      "الرئيسية", 1);
    public static readonly NavItem Sales     = new("sales",     "المبيعات", 2);
    public static readonly NavItem Purchases = new("purchases", "المشتريات", 3);
    public static readonly NavItem Inventory = new("inventory", "المخزون", 4);
    public static readonly NavItem Accounts  = new("accounts",  "الحسابات", 5);
    public static readonly NavItem Reports   = new("reports",   "التقارير", 6);
    public static readonly NavItem Settings  = new("settings",  "الإعدادات", 7);
    public static readonly NavItem MoreTab   = new("more",      "المزيد", 8);

    public static readonly NavItem Treasury = new("reports", "الخزينة والتقارير");
    public static readonly NavItem Help   = new("help",   "المساعدة");
    public static readonly NavItem SalesReturn = new("sales-return", "مرتجع مبيعات");
    public static readonly NavItem PurchaseReturn = new("purchase-return", "مرتجع مشتريات");
    public static readonly NavItem ItemImport = new("items-import", "استيراد أصناف من ملف");
    public static readonly NavItem StockTransfer = new("stock-transfer", "تحويل بين المخازن");
    public static readonly NavItem TreasuryTransfer = new("treasury-transfer", "تحويل بين الخزن والبنوك");
    public static readonly NavItem ReceiptVoucher = new("receipt-voucher", "سند قبض");
    public static readonly NavItem PaymentVoucher = new("payment-voucher", "سند صرف");
    public static readonly NavItem Expenses = new("expenses", "المصروفات");
    public static readonly NavItem Parties = new("parties", "العملاء والموردين");
    public static readonly NavItem Income = new("income", "إيرادات أخرى");
    public static readonly NavItem StockCount = new("stock-count", "جرد المخزون");
    public static readonly NavItem SalesHistory = new("sales-history", "سجل فواتير البيع");
    public static readonly NavItem PurchaseHistory = new("purchase-history", "سجل فواتير الشراء");
    public static readonly NavItem Cheques = new("cheques", "الشيكات");
    public static readonly NavItem PaymentMethods = new("payment-methods", "طرق الدفع");
    public static readonly NavItem ProductCard = new("product-card", "الأصناف: جديد وتعديل");
    public static readonly NavItem Restore = new("restore", "استرجاع نسخة احتياطية");
    public static readonly NavItem Training = new("training", "وضع التدريب (تشغيل / خروج)");
    public static readonly NavItem TrainingWipe = new("training-wipe", "تدريب من الأول (مسح بيانات التدريب)");
    public static readonly NavItem Logout = new("logout", "تسجيل الخروج");

    /// <summary>The 7 screen tabs; the 8th (More) is a popup, not a screen.</summary>
    public static readonly IReadOnlyList<NavItem> Tabs = new[] { Home, Sales, Purchases, Inventory, Accounts, Reports, Settings };
    public static readonly IReadOnlyList<NavItem> MoreItems = new[] { Help, SalesReturn, PurchaseReturn, SalesHistory, PurchaseHistory, Parties, ReceiptVoucher, PaymentVoucher, Expenses, Income, Cheques, PaymentMethods, StockCount, ProductCard, ItemImport, Training, TrainingWipe, Logout };
}
