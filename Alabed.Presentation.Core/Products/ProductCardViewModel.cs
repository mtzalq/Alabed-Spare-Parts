using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Products;

/// <summary>
/// Activity template (MD-09,). Build 1 ships one: "قطع غيار". It hides expiry and batch, shows the OEM number and alternate names,
/// and offers the default units. The card and the invoices read these flags, so there is no expiry/batch/breakage field to leave behind.
/// </summary>
public sealed record ActivityTemplate(string Key, string TitleAr, bool ShowsExpiry, bool ShowsBatch, bool ShowsBreakageGuard, bool ShowsOem, IReadOnlyList<string> DefaultUnits)
{
    public static readonly ActivityTemplate SpareParts = new("spare-parts", "قطع غيار", false, false, false, true, ["قطعة", "علبة", "كرتونة"]);
}

/// <param name="Code">Null or blank: the gateway makes one.</param>
/// <param name="Aliases">OEM number and trade numbers/names, all searchable (INV-11,).</param>
/// <param name="ExtraUnits">Unit name and how many base pieces it holds.</param>
public sealed record ProductCardInput(string? Code, string Name, string? Barcode, IReadOnlyList<string> Aliases,
    IReadOnlyList<(string UnitName, long Factor)> ExtraUnits, string BaseUnitName, Quantity? MinStock, Money? Price,
    IReadOnlyList<string>? RemovedUnits = null, Money? PurchaseCost = null,
    IReadOnlyList<(string Name, Money Price)>? ExtraPrices = null);

/// <summary>One row of the item list: enough to pick the right item (archived ones are shown too, marked).</summary>
public sealed record ProductSummary(string Code, string Name, string? Barcode, bool IsActive, Money? Price);

/// <summary>One extra unit of an item: how many base units it holds. Archived units are kept for old documents and not offered for entry.</summary>
public sealed record UnitData(string Name, long Factor, bool IsArchived);

/// <summary>An item as the card shows it for editing. The base unit is the smallest one (factor 1); Units are the other units.</summary>
public sealed record ProductCardData(string Code, string Name, string? Barcode, bool IsActive, IReadOnlyList<string> Aliases,
    string BaseUnitName, IReadOnlyList<UnitData> Units, Quantity? MinStock, Money? Price, Money? PurchaseCost = null, IReadOnlyList<PriceData>? ExtraPrices = null);

/// <summary>A named extra sale price (for example جملة) of the base unit.</summary>
public sealed record PriceData(string Name, Money Price);

/// <summary>Create is one unit of work: if any part fails nothing is left behind .</summary>
public interface IProductCardGateway
{
    Task<string> CreateAsync(ProductCardInput input, CancellationToken ct = default);
    Task<ProductSummary?> FindByNameAsync(string name, string? exceptCode = null, CancellationToken ct = default);
    Task<IReadOnlyList<ProductSummary>> SearchAsync(string query, CancellationToken ct = default);
    Task<ProductCardData?> LoadAsync(string code, CancellationToken ct = default);
    /// <summary>RPT-05: every movement of the item, oldest first, with the running balance.</summary>
    Task<IReadOnlyList<MovementLine>> MovementsAsync(string code, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<MovementLine>>([]);
    /// <summary>Changes name, barcode, aliases, minimum, price. Adds new units, changes a unit's factor (old documents keep their own snapshot) and removes units: an unused one is deleted, a used one is archived. Returns a note for the screen when something was archived instead of deleted.</summary>
    Task<string?> UpdateAsync(string code, ProductCardInput input, CancellationToken ct = default);
    Task SetActiveAsync(string code, bool active, CancellationToken ct = default);
}

/// <summary>One row of the item movement report (RPT-05): what moved, from which document, and what was left after it.</summary>
public sealed record MovementLine(DateTime Date, string TypeText, string SourceText, string Warehouse, Quantity Quantity, Money? UnitCost, bool CostUnknown, Quantity Balance, DateOnly? BusinessDate = null, bool ApproximateBusinessDate = false, bool? IsCancellation = null)
{
    public string DateText => (BusinessDate is { } day ? Alabed.Presentation.Core.Common.AppFormat.Date(day) : Alabed.Presentation.Core.Common.AppFormat.Date(Date)) + (ApproximateBusinessDate ? " (تقريبي)" : "");
    public string QuantityText => (Quantity.IsPositive ? "+" : "") + Fmt.Qty(Quantity);
    public string CostText => CostUnknown || UnitCost is null ? "غير معروفة" : Fmt.Money(UnitCost.Value);
    public string BalanceText => Fmt.Qty(Balance);
}

/// <summary>Same sentence on the item card and quick-add .</summary>
public static class ProductMessages
{
    public static string DuplicateBarcode(string existingName) =>
        $"الباركود ده متسجل قبل كده على الصنف \"{existingName}\". ابحث عنه بالاسم وضيفه للفاتورة بدل ما تعمل صنف جديد.";
}

/// <summary>New item card, spare-parts template: code, name, barcode, OEM, alternate names, units (قطعة / علبة / كرتونة), minimum stock, selling price.</summary>
public sealed partial class ProductCardViewModel(IProductCardGateway gateway) : ObservableObject
{
    public ActivityTemplate Template { get; } = ActivityTemplate.SpareParts;
    public bool ShowExpiry => Template.ShowsExpiry;
    public bool ShowBatch => Template.ShowsBatch;
    public bool ShowOem => Template.ShowsOem;
    /// <summary>The first unit is the base unit: the smallest one you sell. Other units say how many base units they hold.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BaseUnitName))] private string baseUnitText = ActivityTemplate.SpareParts.DefaultUnits[0];
    public string BaseUnitName => string.IsNullOrWhiteSpace(BaseUnitText) ? Template.DefaultUnits[0] : BaseUnitText.Trim();
    public IReadOnlyList<string> UnitSuggestions => Template.DefaultUnits;
    /// <summary>Other units are hidden until the owner asks for them (D-UX-6).</summary>
    [ObservableProperty] private bool showUnitsEditor;
    public System.Collections.ObjectModel.ObservableCollection<UnitRowViewModel> UnitRows { get; } = [];
    private readonly List<string> removedUnits = [];
    public bool CanEditBaseUnit => !IsEditing;

    /// <summary>Named extra sale prices of the base unit (جملة / قطاعي...). The plain sale price stays the default.</summary>
    [ObservableProperty] private bool showPricesEditor;
    public System.Collections.ObjectModel.ObservableCollection<PriceRowViewModel> PriceRows { get; } = [];
    [RelayCommand] private void TogglePricesEditor() { ShowPricesEditor = !ShowPricesEditor; if (ShowPricesEditor && PriceRows.Count == 0) AddPriceRow(); }
    [RelayCommand] private void AddPriceRow() { PriceRows.Add(new PriceRowViewModel()); ShowPricesEditor = true; }
    [RelayCommand] private void RemovePriceRow(PriceRowViewModel? row) { if (row is not null) PriceRows.Remove(row); }
    public void SetExtraPrice(string name, string priceText)
    {
        var row = PriceRows.FirstOrDefault(r => r.ListName.Trim() == name);
        if (row is null) { row = new PriceRowViewModel { ListName = name }; PriceRows.Add(row); }
        row.PriceText = priceText; ShowPricesEditor = true;
    }

    [RelayCommand] private void ToggleUnitsEditor() { ShowUnitsEditor = !ShowUnitsEditor; if (ShowUnitsEditor && UnitRows.Count == 0) AddUnitRow(); }

    [RelayCommand]
    private void AddUnitRow()
    {
        var suggestion = Template.DefaultUnits.Skip(1).FirstOrDefault(n => n != BaseUnitName && UnitRows.All(r => r.UnitName.Trim() != n)) ?? "";
        UnitRows.Add(new UnitRowViewModel(this) { UnitName = suggestion }); ShowUnitsEditor = true;
    }

    [RelayCommand]
    private void RemoveUnitRow(UnitRowViewModel? row)
    {
        if (row is null) return;
        UnitRows.Remove(row);
        if (row.IsExisting) removedUnits.Add(row.UnitName.Trim());
    }

    /// <summary>Sets (or adds) an extra unit by name. Used by the screen and by tests.</summary>
    public void SetUnit(string unitName, string factorText)
    {
        var row = UnitRows.FirstOrDefault(r => r.UnitName.Trim() == unitName);
        if (row is null) { row = new UnitRowViewModel(this) { UnitName = unitName }; UnitRows.Add(row); }
        row.FactorText = factorText; ShowUnitsEditor = true;
    }

    [ObservableProperty] private string code = "";
    [ObservableProperty] private string name = "";
    [ObservableProperty] private string barcode = "";
    [ObservableProperty] private string oem = "";
    [ObservableProperty] private string aliasesText = "";
    [ObservableProperty] private string minStockText = "";
    [ObservableProperty] private string priceText = "";
    /// <summary>Optional. Prefills purchase lines; never needed to save the item.</summary>
    [ObservableProperty] private string purchaseCostText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    private static bool Factor(string text, out long factor)
    {
        factor = 0;
        if (!Alabed.Grid.InputText.TryParseWhole(text, out factor) || factor < 2) return false;
        return true;
    }

    // ---- item movement report (RPT-05) ----
    public System.Collections.ObjectModel.ObservableCollection<MovementLine> Movements { get; } = [];
    [ObservableProperty] private bool showMovements;
    [ObservableProperty] private string movementsNote = "";

    [RelayCommand]
    public async Task ShowMovementsAsync()
    {
        if (!IsEditing || editingCode is null) { Report(true, "افتح صنف من البحث الأول عشان تشوف حركته."); return; }
        try
        {
            var rows = await gateway.MovementsAsync(editingCode);
            Movements.Clear(); foreach (var r in rows) Movements.Add(r);
            MovementsNote = rows.Count == 0 ? "مفيش حركة على الصنف ده لسه. الحركة بتظهر لما تتبّع المخزون يكون شغال." : $"الرصيد الحالي: {Alabed.Presentation.Core.Sales.Fmt.Qty(rows[^1].Balance)}";
            if (rows.Any(r => r.ApproximateBusinessDate)) MovementsNote += " تنبيه: بعض تواريخ العمل قديمة وتقريبية، راجع المستند الأصلي.";
            ShowMovements = true;
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand] public void HideMovements() => ShowMovements = false;

    // ---- edit / archive (T-INV-14a) ----
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool isEditing;
    [ObservableProperty] private bool isArchived;
    [ObservableProperty] private bool askSameName;
    private string? editingCode;
    private bool sameNameConfirmed;
    public System.Collections.ObjectModel.ObservableCollection<ProductSummary> Results { get; } = [];
    public string Title => IsEditing ? $"تعديل الصنف (كود {editingCode})" : "صنف جديد (قطع غيار)";
    public string SaveLabel => IsEditing ? "احفظ التعديل" : "احفظ الصنف";
    public string ArchiveLabel => IsArchived ? "رجّع الصنف للبيع" : "أرشف الصنف (يتشال من البيع)";
    public bool CanArchive => IsEditing;
    partial void OnIsEditingChanged(bool value) { OnPropertyChanged(nameof(CanEditBaseUnit)); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(SaveLabel)); OnPropertyChanged(nameof(CanArchive)); }
    partial void OnIsArchivedChanged(bool value) => OnPropertyChanged(nameof(ArchiveLabel));
    partial void OnNameChanged(string value) { sameNameConfirmed = false; AskSameName = false; }

    [RelayCommand]
    public async Task SearchAsync()
    {
        Results.Clear();
        if (string.IsNullOrWhiteSpace(SearchText)) { Report(true, "اكتب اسم الصنف أو الكود أو الباركود أو رقم OEM الأول."); return; }
        foreach (var r in await gateway.SearchAsync(SearchText.Trim())) Results.Add(r);
        if (Results.Count == 0) Report(true, "مفيش صنف بالاسم ده. اتأكد من الكتابة أو سجّله كصنف جديد.");
        else Report(false, $"لقينا {Results.Count} صنف. اختار واحد عشان تعدله.");
    }

    [RelayCommand]
    public async Task OpenAsync(ProductSummary? item)
    {
        if (item is null) return;
        var d = await gateway.LoadAsync(item.Code);
        if (d is null) { Report(true, "الصنف ده مش موجود. دوّر عليه تاني."); return; }
        editingCode = d.Code; IsEditing = true; IsArchived = !d.IsActive; AskSameName = false; ShowMovements = false; Movements.Clear();
        Name = d.Name; sameNameConfirmed = false; Code = d.Code; Barcode = d.Barcode ?? "";
        Oem = ""; AliasesText = string.Join("\n", d.Aliases);
        BaseUnitText = d.BaseUnitName; UnitRows.Clear(); removedUnits.Clear();
        foreach (var u in d.Units) UnitRows.Add(new UnitRowViewModel(this) { UnitName = u.Name, FactorText = u.Factor.ToString(CultureInfo.InvariantCulture), IsExisting = true, IsArchived = u.IsArchived });
        ShowUnitsEditor = UnitRows.Count > 0;
        MinStockText = d.MinStock is { } m ? Fmt(m.Thousandths, 3) : "";
        PriceText = d.Price is { } p ? Fmt(p.Piastres, 2) : "";
        PurchaseCostText = d.PurchaseCost is { } pc ? Fmt(pc.Piastres, 2) : "";
        PriceRows.Clear();
        foreach (var x in d.ExtraPrices ?? []) PriceRows.Add(new PriceRowViewModel { ListName = x.Name, PriceText = Fmt(x.Price.Piastres, 2) });
        ShowPricesEditor = PriceRows.Count > 0;
        OnPropertyChanged(nameof(Title));
        Report(false, IsArchived ? "الصنف ده مؤرشف ومش بيظهر في البيع. تقدر ترجّعه." : "عدّل اللي محتاجه واضغط احفظ التعديل.");
    }

    private static string Fmt(long scaled, int digits)
    {
        var f = (long)Math.Pow(10, digits); var whole = scaled / f; var frac = scaled % f;
        return frac == 0 ? whole.ToString(CultureInfo.InvariantCulture) : $"{whole}.{frac.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0').TrimEnd('0')}";
    }

    [RelayCommand]
    public void StartNew()
    {
        editingCode = null; IsEditing = false; IsArchived = false; AskSameName = false; ShowMovements = false; Movements.Clear();
        Code = Name = Barcode = Oem = AliasesText = MinStockText = PriceText = PurchaseCostText = "";
        PriceRows.Clear(); ShowPricesEditor = false;
        BaseUnitText = Template.DefaultUnits[0]; UnitRows.Clear(); removedUnits.Clear(); ShowUnitsEditor = false;
        OnPropertyChanged(nameof(Title)); Report(false, "");
    }

    [RelayCommand]
    public async Task ToggleArchiveAsync()
    {
        if (editingCode is null) return;
        try
        {
            await gateway.SetActiveAsync(editingCode, IsArchived);
            IsArchived = !IsArchived;
            Report(false, IsArchived ? $"اتأرشف الصنف {Name}. مش هيظهر في البيع، وفواتيره القديمة زي ما هي." : $"رجع الصنف {Name} للبيع.");
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task OpenExistingAsync()
    {
        var hit = await gateway.FindByNameAsync(Name.Trim(), editingCode);
        if (hit is null) { Report(true, "الصنف ده مش موجود دلوقتي. جرّب تدوّر عليه."); return; }
        await OpenAsync(hit);
    }

    [RelayCommand]
    public async Task SaveAnywayAsync() { sameNameConfirmed = true; AskSameName = false; await SaveAsync(); }

    [RelayCommand]
    public async Task SaveAsync()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) problems.Add("اكتب اسم الصنف.");
        if (string.IsNullOrWhiteSpace(BaseUnitText)) problems.Add("اكتب الوحدة الأساسية (أصغر وحدة بتبيعها).");
        var extra = new List<(string, long)>();
        var seenNames = new HashSet<string> { BaseUnitName };
        foreach (var row in UnitRows.Where(r => !r.IsArchived))
        {
            var n = row.UnitName.Trim();
            if (n.Length == 0 && string.IsNullOrWhiteSpace(row.FactorText)) continue;      // an empty row is ignored
            if (n.Length == 0) { problems.Add("اكتب اسم الوحدة في كل صف."); continue; }
            if (!seenNames.Add(n)) { problems.Add($"الوحدة \"{n}\" مكررة أو هي نفس الوحدة الأساسية."); continue; }
            if (!Factor(row.FactorText, out var f)) { problems.Add($"اكتب {n} يساوي كام {BaseUnitName}: رقم صحيح أكبر من 1."); continue; }
            extra.Add((n, f));
        }
        Quantity? min = null;
        if (!string.IsNullOrWhiteSpace(MinStockText))
        { if (ScaledNumber.TryParse(MinStockText.Trim(), 3, out var m) && m >= 0) min = Quantity.FromThousandths(m); else problems.Add("الحد الأدنى للمخزون لازم يكون رقم."); }
        Money? price = null;
        if (!string.IsNullOrWhiteSpace(PriceText))
        { if (LineEntry.ParsePricePiastres(PriceText.Trim()) is { } p) price = Money.FromPiastres(p); else problems.Add("سعر البيع لازم يكون رقم."); }
        Money? cost = null;
        if (!string.IsNullOrWhiteSpace(PurchaseCostText))
        { if (LineEntry.ParsePricePiastres(PurchaseCostText.Trim()) is { } c) cost = Money.FromPiastres(c); else problems.Add("سعر الشراء لازم يكون رقم."); }
        var extraPrices = new List<(string Name, Money Price)>();
        var seenLists = new HashSet<string>();
        foreach (var row in PriceRows)
        {
            var n = row.ListName.Trim();
            if (n.Length == 0 && string.IsNullOrWhiteSpace(row.PriceText)) continue;
            if (n.Length == 0) { problems.Add("اكتب اسم السعر (مثلاً جملة) في كل صف."); continue; }
            if (n == "الافتراضية" || !seenLists.Add(n)) { problems.Add($"اسم السعر ({n}) مكرر. اكتب اسم تاني."); continue; }
            if (LineEntry.ParsePricePiastres(row.PriceText.Trim()) is { } xp && row.PriceText.Trim().Length > 0) extraPrices.Add((n, Money.FromPiastres(xp)));
            else problems.Add($"سعر ({n}) لازم يكون رقم.");
        }
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }

        var aliases = new List<string>();
        if (!string.IsNullOrWhiteSpace(Oem)) aliases.Add(Oem.Trim());
        aliases.AddRange(AliasesText.Split(['\n', '\r', '،', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        try
        {
            if (!sameNameConfirmed && await gateway.FindByNameAsync(Name.Trim(), editingCode) is { } same)
            {
                AskSameName = true;
                Report(true, $"في صنف بنفس الاسم ({same.Code}). افتحه لو هو ده، أو اضغط \"احفظ برضه\" لو ده صنف تاني.");
                return;
            }
            var input = new ProductCardInput(string.IsNullOrWhiteSpace(Code) ? null : Code.Trim(), Name.Trim(),
                string.IsNullOrWhiteSpace(Barcode) ? null : Barcode.Trim(), aliases.Distinct().ToList(), extra, BaseUnitName, min, price, removedUnits.ToList(), cost, extraPrices);
            if (editingCode is not null)
            {
                var note = await gateway.UpdateAsync(editingCode, input);
                removedUnits.Clear();
                foreach (var r in UnitRows) r.IsExisting = r.IsExisting || extra.Any(x => x.Item1 == r.UnitName.Trim());
                Report(false, $"اتحفظ تعديل الصنف {Name.Trim()}." + (note is null ? "" : " " + note));
                sameNameConfirmed = false;
                return;
            }
            var saved = await gateway.CreateAsync(new ProductCardInput(string.IsNullOrWhiteSpace(Code) ? null : Code.Trim(), Name.Trim(),
                string.IsNullOrWhiteSpace(Barcode) ? null : Barcode.Trim(), aliases.Distinct().ToList(), extra, BaseUnitName, min, price, null, cost, extraPrices));
            Report(false, $"اتسجل الصنف {Name.Trim()} (كود {saved}). تقدر تضيف صنف تاني، الوحدات والسعر والحد الأدنى فضلوا زي ما هما.");
            Code = Barcode = Oem = AliasesText = "";
            Name = "";   //: units, minimum and price stay for the next similar item
            sameNameConfirmed = false;
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}

/// <summary>One extra unit in the editor: "[name] يساوي [N] [base unit]".</summary>
public sealed partial class PriceRowViewModel : ObservableObject
{
    [ObservableProperty] private string listName = "";
    [ObservableProperty] private string priceText = "";
}

public sealed partial class UnitRowViewModel(ProductCardViewModel owner) : ObservableObject
{
    [ObservableProperty] private string unitName = "";
    [ObservableProperty] private string factorText = "";
    [ObservableProperty] private bool isExisting;
    [ObservableProperty] private bool isArchived;
    public string BaseUnitName => owner.BaseUnitName;
    public bool IsNew => !IsExisting;
    partial void OnIsExistingChanged(bool value) => OnPropertyChanged(nameof(IsNew));
    public string Hint => IsArchived ? "موقوفة: بتظهر في الفواتير القديمة بس" : "";
}
