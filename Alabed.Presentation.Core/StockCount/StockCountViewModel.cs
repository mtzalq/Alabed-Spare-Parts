using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.StockCount;

public interface IStockCountGateway
{
    /// <summary>INV-01/T-INV-01a: counting only exists when stock tracking is on.</summary>
    Task<bool> IsTrackingAsync(CancellationToken ct = default);
    /// <summary>Opens a draft count session for the main warehouse (created on first use). Returns the session id and its number.</summary>
    Task<(Guid Id, string Number)> CreateSessionAsync(DateOnly date, CancellationToken ct = default);
    Task<(Guid Id, string Number)> CreateSessionForWarehouseAsync(DateOnly date, Guid? warehouseId, CancellationToken ct = default) => CreateSessionAsync(date, ct);
    Task<Quantity> BookQuantityForWarehouseAsync(Guid productId, Guid? warehouseId, CancellationToken ct = default) => BookQuantityAsync(productId, ct);
    /// <summary>Book quantity of the item in the main warehouse, replayed from its movements.</summary>
    Task<Quantity> BookQuantityAsync(Guid productId, CancellationToken ct = default);
    Task SetCountAsync(Guid sessionId, Guid productId, Quantity counted, CancellationToken ct = default);
    /// <summary>Delete one counted line from an open session (backend v36). Default: fall back to resetting the count to the book quantity.</summary>
    async Task RemoveCountAsync(Guid sessionId, Guid productId, CancellationToken ct = default) => await SetCountAsync(sessionId, productId, await BookQuantityAsync(productId, ct), ct);
    /// <summary>Approves the session. Uncounted items are left as they are.</summary>
    Task ApproveAsync(Guid sessionId, CancellationToken ct = default);
    /// <summary>Products in an open session whose surplus has no known cost yet. The screen asks for a unit cost for each before approving.</summary>
    Task<IReadOnlyList<Guid>> SurplusNeedingCostAsync(Guid sessionId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([]);
    /// <summary>Approves the session, supplying the unit cost the user typed for each surplus product (pounds per unit).</summary>
    Task ApproveWithCostsAsync(Guid sessionId, IReadOnlyDictionary<Guid, decimal> unitCosts, CancellationToken ct = default) => ApproveAsync(sessionId, ct);
    /// <summary>Old product/warehouse balances below zero (from before the no-negative rule). Read-only list for the تصفير button.</summary>
    Task<IReadOnlyList<NegativeBalanceItem>> NegativeBalancesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NegativeBalanceItem>>([]);
    /// <summary>Owner button: zeroes every negative balance (one correction movement per row at cost 0, audited). Returns the fixed rows.</summary>
    Task<IReadOnlyList<NegativeBalanceItem>> ZeroNegativeBalancesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<NegativeBalanceItem>>([]);
}

/// <summary>One negative product/warehouse balance, for the تصفير الأرصدة السالبة list.</summary>
public sealed record NegativeBalanceItem(string ProductName, string WarehouseName, decimal OnHand)
{
    public string OnHandText => OnHand.ToString("0.###", CultureInfo.InvariantCulture);
}

public sealed partial class CountLine(Guid productId, string name, string unit, Quantity book, Quantity counted) : ObservableObject
{
    public Guid ProductId { get; } = productId;
    public string Name { get; } = name;
    public string Unit { get; } = unit;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BookText), nameof(DifferenceQty), nameof(DifferenceText), nameof(StatusText))] private Quantity book = book;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CountedText), nameof(DifferenceQty), nameof(DifferenceText), nameof(StatusText))] private Quantity counted = counted;
    public string BookText => Fmt.Qty(Book);
    public string CountedText => Fmt.Qty(Counted);
    public Quantity DifferenceQty => Counted - Book;
    public string DifferenceText => (DifferenceQty.IsPositive ? "+" : "") + Fmt.Qty(DifferenceQty);
    public string StatusText => DifferenceQty.IsZero ? "مطابق" : DifferenceQty.IsPositive ? "زيادة" : "عجز";
}

/// <summary>One surplus item the backend could not cost: the user types the unit cost.</summary>
public sealed partial class SurplusCostEntry(Guid productId, string name, string unit, string surplusText) : ObservableObject
{
    public Guid ProductId { get; } = productId;
    public string Name { get; } = name;
    public string Unit { get; } = unit;
    public string SurplusText { get; } = surplusText;
    [ObservableProperty] private string costText = "";
}

/// <summary>INV-08: new count session, enter counted quantities per item, see book vs counted, approve with a plain confirm. Approved sessions are locked.</summary>
public sealed partial class StockCountViewModel(IStockCountGateway gateway, IProductSearch search, Func<DateTime>? clock = null) : ObservableObject, IShortcutTarget
{
    /// <summary>Esc closes an open confirm. Nothing else is handled here.</summary>
    public bool HandleAction(string actionId)
    {
        if (actionId != "cancel") return false;
        if (IsAskingSurplusCost) { IsAskingSurplusCost = false; return true; }
        if (IsConfirming) { IsConfirming = false; return true; }
        if (IsConfirmingZero) { IsConfirmingZero = false; return true; }
        if (IsListingNegatives) { IsListingNegatives = false; return true; }
        return false;
    }

    public Alabed.Presentation.Core.Common.WarehouseSelection Warehouse { get; } = new();
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    private Guid? sessionId;

    public ObservableCollection<CountLine> Lines { get; } = new();
    public ObservableCollection<ProductHit> Results { get; } = new();

    [ObservableProperty] private string dateText = "";
    [ObservableProperty] private string sessionNumber = "";
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private ProductHit? picked;
    [ObservableProperty] private string pickedBookText = "";
    [ObservableProperty] private string countText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit))] private bool isApproved;
    [ObservableProperty] private bool isConfirming;
    [ObservableProperty] private string confirmText = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit))] private bool trackingOff;
    public bool CanEdit => !IsApproved && !TrackingOff;
    public bool HasSession => sessionId is not null;
    /// <summary>True while a started, not yet approved count has lines (the shell can warn before leaving).</summary>
    public bool HasUnapprovedCount => sessionId is not null && !IsApproved && Lines.Count > 0;

    private void Report(bool error, string text) { IsError = error; Message = text; }

    // ---- تصفير الأرصدة السالبة (old rows from before the no-negative rule) ----
    public ObservableCollection<NegativeBalanceItem> NegativeRows { get; } = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasNegativeRows))] private bool isListingNegatives;
    [ObservableProperty] private bool isConfirmingZero;
    public bool HasNegativeRows => NegativeRows.Count > 0;

    /// <summary>Shows the list of negative balances first; nothing changes yet.</summary>
    [RelayCommand]
    private async Task ShowNegativeBalancesAsync()
    {
        try
        {
            NegativeRows.Clear(); foreach (var r in await gateway.NegativeBalancesAsync()) NegativeRows.Add(r);
            IsListingNegatives = true; IsConfirmingZero = false;
            OnPropertyChanged(nameof(HasNegativeRows));
            Report(false, NegativeRows.Count == 0 ? "مفيش أرصدة سالبة. كله تمام." : "");
        }
        catch (Exception ex) { Report(true, "مقدرتش أجيب الأرصدة السالبة" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". جرّب تاني."); }
    }

    [RelayCommand] private void AskZeroNegatives() { if (HasNegativeRows) IsConfirmingZero = true; }
    [RelayCommand] private void CancelZeroNegatives() => IsConfirmingZero = false;

    [RelayCommand]
    private async Task ConfirmZeroNegativesAsync()
    {
        IsConfirmingZero = false;
        try
        {
            var fixedRows = await gateway.ZeroNegativeBalancesAsync();
            NegativeRows.Clear(); IsListingNegatives = false; OnPropertyChanged(nameof(HasNegativeRows));
            Report(false, fixedRows.Count == 0 ? "مفيش أرصدة سالبة." : $"اتصفّر {fixedRows.Count} رصيد سالب. الأصناف دي بقت رصيدها صفر — لو لسه فيه بضاعة فعلية سجّلها بجرد أو فاتورة شراء.");
            if (Picked is { } p) PickedBookText = Fmt.Qty(await gateway.BookQuantityForWarehouseAsync(p.ProductId, Warehouse.Id));   // the open line's book quantity may have changed
        }
        catch (Exception ex) { Report(true, "التصفير مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message) + ". جرّب تاني."); }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        await Warehouse.LoadAsync();
        TrackingOff = !await gateway.IsTrackingAsync();
        if (TrackingOff) Report(true, "تتبّع المخزون مش شغال حاليا، فالجرد مش متاح. فعّله من الإعدادات الأول.");
        if (string.IsNullOrEmpty(DateText)) DateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    public void NewCount()
    {
        Warehouse.NewDocument();
        sessionId = null; SessionNumber = ""; IsApproved = false; IsConfirming = false;
        Lines.Clear(); Results.Clear(); Picked = null; PickedBookText = ""; CountText = ""; SearchText = "";
        DateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        Report(false, "جرد جديد. دوّر على صنف واكتب الكمية اللي عدّيتها.");
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        Results.Clear();
        if (string.IsNullOrWhiteSpace(SearchText)) { Report(true, "اكتب اسم الصنف أو الكود أو الباركود الأول."); return; }
        var hits = await search.SearchAsync(SearchText.Trim(), 8);
        foreach (var h in hits) Results.Add(h);
        if (Results.Count == 0) { Report(true, "مفيش صنف بالاسم ده. جرّب كلمة تانية."); return; }
        Report(false, "");
        if (Results.Count == 1) await PickAsync(Results[0]);
    }

    [RelayCommand]
    public async Task PickAsync(ProductHit? hit)
    {
        if (hit is null) return;
        Picked = hit; Results.Clear(); SearchText = hit.Name;
        try { PickedBookText = Fmt.Qty(await gateway.BookQuantityForWarehouseAsync(hit.ProductId, Warehouse.Id)); }
        catch (DomainException ex) { Picked = null; PickedBookText = ""; Report(true, ReturnsText.Arabic(ex.Message)); return; }
        CountText = "";
    }

    [RelayCommand]
    public async Task AddCountAsync()
    {
        if (IsApproved) { Report(true, "الجرد ده اتعتمد ومينفعش يتعدّل. ابدأ جرد جديد."); return; }
        if (Picked is not { } hit) { Report(true, "اختار الصنف الأول."); return; }
        if (!ScaledNumber.TryParse(CountText?.Trim(), 3, out var thousandths) || thousandths < 0)
        { Report(true, "اكتب الكمية اللي عدّيتها كرقم (الصفر مسموح)."); return; }
        var counted = Quantity.FromThousandths(thousandths);
        try
        {
            if (!DateOnlyTryParse(DateText, out var date)) { Report(true, "التاريخ لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/11/2026."); return; }
            if (sessionId is null)
            {
                var (id, number) = await gateway.CreateSessionForWarehouseAsync(date, Warehouse.Id);
                sessionId = id; SessionNumber = number; Warehouse.IsLocked = true;
            }
            var book = await gateway.BookQuantityForWarehouseAsync(hit.ProductId, Warehouse.Id);
            await gateway.SetCountAsync(sessionId!.Value, hit.ProductId, counted);
            var line = Lines.FirstOrDefault(l => l.ProductId == hit.ProductId);
            if (line is null) Lines.Add(new CountLine(hit.ProductId, hit.Name, hit.UnitName, book, counted));
            else { line.Book = book; line.Counted = counted; }
            OnPropertyChanged(nameof(HasSession)); OnPropertyChanged(nameof(HasUnapprovedCount));
            var diff = counted - book;
            Report(false, diff.IsZero ? $"{hit.Name}: الكمية مطابقة." : $"{hit.Name}: الفرق {(diff.IsPositive ? "+" : "")}{Fmt.Qty(diff)}.");
            Picked = null; PickedBookText = ""; CountText = ""; SearchText = "";
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    internal static bool DateOnlyTryParse(string? text, out DateOnly date)
        => Alabed.Grid.InputText.TryParseDate(text?.Trim(), out date);

    [RelayCommand]
    public async Task RemoveLineAsync(CountLine? line)
    {
        if (line is null || IsApproved || sessionId is not { } id) return;
        try
        {
            await gateway.RemoveCountAsync(id, line.ProductId);   // backend v36: the count line is really deleted
            Lines.Remove(line);
            Report(false, $"{line.Name} اتشال من الجرد ومش هيتعدّل.");
            OnPropertyChanged(nameof(HasUnapprovedCount));
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    [RelayCommand]
    public async Task AskApproveAsync()
    {
        if (IsApproved || TrackingOff) return;
        if (sessionId is null || Lines.Count == 0) { Report(true, "مفيش أصناف معدودة لسه. ضيف صنف واحد على الأقل قبل الاعتماد."); return; }
        try { foreach (var l in Lines) l.Book = await gateway.BookQuantityForWarehouseAsync(l.ProductId, Warehouse.Id); }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); return; }

        // Ask the backend which surplus lines still need a typed unit cost, BEFORE approving: a cost-less surplus
        // is refused at approval, so the screen asks first instead of failing a confirmation the owner already gave.
        if (sessionId is { } sid)
        {
            try
            {
                var need = await gateway.SurplusNeedingCostAsync(sid);
                if (need.Count > 0)
                {
                    var missing = need.Where(id => Lines.All(l => l.ProductId != id)).ToList();
                    if (missing.Count > 0)
                    {
                        Report(true, "في صنف زيادته محتاجة تكلفة ومش ظاهر في الشاشة. اقفل الجرد وافتحه تاني، ولو فضلت كده بلّغني.");
                        return;
                    }
                    SurplusCosts.Clear();
                    foreach (var l in Lines.Where(l => need.Contains(l.ProductId)))
                        SurplusCosts.Add(new SurplusCostEntry(l.ProductId, l.Name, l.Unit, Fmt.Qty(l.DifferenceQty)));
                    IsConfirming = false; IsAskingSurplusCost = true;
                    Report(false, "في أصناف زيادتها محتاجة تكلفة الوحدة قبل الاعتماد. اكتب التكلفة واعتمد.");
                    return;
                }
            }
            catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); return; }
        }
        var diffs = Lines.Count(l => !l.DifferenceQty.IsZero);
        ConfirmText = diffs == 0
            ? "كل الكميات المعدودة مطابقة للمخزون، مفيش حاجة هتتغيّر. الجرد هيتثبّت ومينفعش يتعدّل بعد كده. تكمّل؟"
            : $"المخزون هيتعدّل لـ {diffs} صنف حسب الجرد. الأصناف اللي ماعدّيتهاش مش هتتأثر. الجرد هيتثبّت ومينفعش يتعدّل بعد كده. تكمّل؟";
        IsConfirming = true;
    }

    [RelayCommand] public void CancelApprove() => IsConfirming = false;

    // ---- surplus with no known cost: the backend never stores a surplus without a cost, so the screen asks for it ----
    /// <summary>The backend's refusal for a surplus it cannot cost carries this wording; the real-host test pins it so a change there fails loudly.</summary>
    internal const string NeedCostMarker = "تكلفة الوحدة للأصناف";
    public ObservableCollection<SurplusCostEntry> SurplusCosts { get; } = new();
    [ObservableProperty] private bool isAskingSurplusCost;
    [RelayCommand] private void CancelSurplusCosts() => IsAskingSurplusCost = false;

    private void AskSurplusCosts()
    {
        SurplusCosts.Clear();
        foreach (var l in Lines.Where(l => l.DifferenceQty.IsPositive)) SurplusCosts.Add(new SurplusCostEntry(l.ProductId, l.Name, l.Unit, Fmt.Qty(l.DifferenceQty)));
        IsAskingSurplusCost = SurplusCosts.Count > 0;
    }

    [RelayCommand]
    public async Task ConfirmSurplusCostsAsync()
    {
        if (!IsAskingSurplusCost || sessionId is not { } id) return;
        var costs = new Dictionary<Guid, decimal>(); var problems = new List<string>();
        foreach (var e in SurplusCosts)
        {
            if (string.IsNullOrWhiteSpace(e.CostText)) continue;   // left blank: the backend may already know that item's cost
            if (LineEntry.ParsePricePiastres(e.CostText) is not { } p || p <= 0) { problems.Add($"{e.Name}: اكتب تكلفة الوحدة بالجنيه، أكبر من صفر."); continue; }
            costs[e.ProductId] = p / 100m;
        }
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            await gateway.ApproveWithCostsAsync(id, costs);
            IsAskingSurplusCost = false; IsApproved = true;
            OnPropertyChanged(nameof(HasUnapprovedCount));
            Report(false, $"اتعتمد الجرد رقم {SessionNumber} والمخزون اتعدّل.");
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }   // the prompt stays open
    }

    [RelayCommand]
    public async Task ConfirmApproveAsync()
    {
        if (!IsConfirming || sessionId is not { } id) return;
        IsConfirming = false;
        try
        {
            await gateway.ApproveAsync(id);
            IsApproved = true;
            OnPropertyChanged(nameof(HasUnapprovedCount));
            Report(false, $"اتعتمد الجرد رقم {SessionNumber} والمخزون اتعدّل.");
        }
        catch (DomainException ex) when (ex.Message.Contains(NeedCostMarker))
        {
            AskSurplusCosts();
            Report(true, ReturnsText.Arabic(ex.Message));   // the backend's own wording, with the cost boxes right under it
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}
