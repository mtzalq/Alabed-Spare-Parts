using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Domain.Common;
using Alabed.Grid;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Sales;

namespace Alabed.Presentation.Core.Transfers;

public sealed record WarehouseOption(Guid Id, string Name, bool IsMain = false)
{
    /// <summary>What the pickers show: the name, with a "main" tag on the one marked main.</summary>
    public string DisplayName => IsMain ? $"{Name} (الرئيسي)" : Name;
}
public sealed record TreasuryTransferRow(string Number, string DateText, string From, string To, string AmountText, string? Notes);

/// <summary>One posted warehouse transfer as the screen lists it. A voided one carries its reason, never a bare flag.</summary>
public sealed record PostedTransferRow(Guid Id, string Number, string DateText, string Route, bool IsVoided, string? VoidReason)
{
    public string StatusText => IsVoided ? $"ملغي — {VoidReason}" : "مرحّل";
    public string Line => $"تحويل رقم {Number} · {DateText} · {Route}";
}

public interface ITreasuryTransferGateway
{
    Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default);
    Task<string> TransferAsync(DateOnly date, Guid fromId, Guid toId, decimal amountPounds, string? notes, CancellationToken ct = default);
    Task<IReadOnlyList<TreasuryTransferRow>> ListAsync(DateOnly from, CancellationToken ct = default);
}

/// <summary>Move money between two cashboxes or bank accounts (TRE transfer). Not strict on balance (PO decision). Shows this month's transfers.</summary>
public sealed partial class TreasuryTransferViewModel(ITreasuryTransferGateway gateway, Func<DateTime>? clock = null) : ObservableObject
{
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    public ObservableCollection<PaymentMethodOption> Methods { get; } = new();
    public ObservableCollection<TreasuryTransferRow> Rows { get; } = new();
    [ObservableProperty] private PaymentMethodOption? fromMethod;
    [ObservableProperty] private PaymentMethodOption? toMethod;
    [ObservableProperty] private string dateText = "";
    [ObservableProperty] private string amountText = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;
    private void Report(bool error, string text) { IsError = error; Message = text; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        DateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        Methods.Clear(); foreach (var m in await gateway.PaymentMethodsAsync()) Methods.Add(m);
        if (FromMethod is null) { var cash = Methods.Where(m => m.IsCash).ToList(); FromMethod = cash.Count == 1 ? cash[0] : null; }   // from: the single cash method
        if (ToMethod is null) { var bank = Methods.Where(m => !m.IsCash).ToList(); ToMethod = bank.Count == 1 ? bank[0] : null; }   // to: the single non-cash method; otherwise the user picks
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var today = DateOnly.FromDateTime(now());
        Rows.Clear(); foreach (var r in await gateway.ListAsync(new DateOnly(today.Year, today.Month, 1))) Rows.Add(r);
    }

    [RelayCommand]
    public async Task TransferAsync()
    {
        var problems = new List<string>();
        if (FromMethod is null || ToMethod is null) problems.Add("اختار الخزينة اللي هتطلع منها والخزينة اللي هتدخل فيها.");
        else if (FromMethod.Id == ToMethod.Id) problems.Add("الخزينتين لازم يبقوا مختلفين.");
        if (!Alabed.Grid.InputText.TryParseDate(DateText?.Trim(), out var date)) problems.Add("التاريخ لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/11/2026.");
        if (!ScaledNumber.TryParse(AmountText?.Trim(), 2, out var piastres) || piastres <= 0) problems.Add("اكتب مبلغ أكبر من صفر.");
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        try
        {
            var number = await gateway.TransferAsync(date, FromMethod!.Id, ToMethod!.Id, piastres / 100m, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
            Report(false, $"اتحوّل {Fmt.Money(Money.FromPiastres(piastres))} ج من {FromMethod.Name} إلى {ToMethod.Name} (تحويل رقم {number}).");
            AmountText = ""; Notes = "";
            await RefreshAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}

public interface IStockTransferGateway
{
    Task<bool> IsTrackingAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WarehouseOption>> WarehousesAsync(CancellationToken ct = default);
    Task AddWarehouseAsync(string name, CancellationToken ct = default);
    Task SetMainWarehouseAsync(Guid warehouseId, CancellationToken ct = default);
    /// <summary>Stage 10.1: the batches that still hold a balance in the source warehouse, oldest expiry first. Empty for an item that does not track expiry.</summary>
    Task<IReadOnlyList<BatchOption>> BatchesAsync(Guid productId, Guid fromWarehouseId, CancellationToken ct = default);
    /// <summary>The item's whole balance in the source warehouse, every batch together, so the line can show it instead of a placeholder.</summary>
    Task<decimal> SourceBalanceAsync(Guid productId, Guid warehouseId, CancellationToken ct = default);
    Task<string> TransferAsync(DateOnly date, Guid fromId, Guid toId, IReadOnlyList<(Guid ProductId, decimal Quantity, Guid? BatchId)> lines, string? notes, CancellationToken ct = default);
    /// <summary>Stage 10.2: the posted transfers, newest first, each with whether it is voided and why.</summary>
    Task<IReadOnlyList<PostedTransferRow>> ListAsync(CancellationToken ct = default);
    /// <summary>Stage 10.2: void a posted transfer with a written reason. The backend refuses every case that matters in Arabic.</summary>
    Task VoidTransferAsync(Guid transferId, string reason, CancellationToken ct = default);
    /// <summary>Stage 10.2: what the printed transfer shows, including the batch of every line. Null when the transfer is gone.</summary>
    Task<TransferPrintModel?> TransferPrintModelAsync(Guid transferId, CancellationToken ct = default);
}

/// <summary>One batch that can leave the source warehouse. Balance is that batch's own quantity there, not the item's.</summary>
public sealed record BatchOption(Guid Id, string BatchNo, DateOnly? ExpiryDate, decimal BalanceUnits)
{
    public bool IsNone => Id == Guid.Empty;
    /// <summary>«رقم التشغيلة · الصلاحية · المتاح». The header names the three parts; a batch with no expiry says so instead of leaving a gap.</summary>
    public string DisplayText
    {
        get
        {
            if (IsNone) return BatchNo;
            var expiry = ExpiryDate is { } d
                ? d.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture)
                : "بلا صلاحية";
            return $"{BatchNo} · {expiry} · {BalanceUnits.ToString("#,##0.###", CultureInfo.InvariantCulture)}";
        }
    }
}

public sealed partial class TransferLineViewModel(ProductHit hit) : ObservableObject
{
    public ProductHit Hit { get; } = hit;
    public string Name => Hit.Name;
    /// <summary>Quantities here are always base units; a pack unit name would mislabel them.</summary>
    public string Unit => Hit.BasePerUnit == 1m ? Hit.UnitName : "الوحدة الأساسية";
    /// <summary>What the source warehouse holds of this item, batches together. Shown on the line so a transfer is never typed blind.</summary>
    [ObservableProperty] private decimal availableUnits = -1m;
    public string AvailableText => AvailableUnits < 0 ? "غير متاح" : AvailableUnits.ToString("#,##0.###", CultureInfo.InvariantCulture);
    /// <summary>Stage 10.1: the picker is for expiry-tracked items only.</summary>
    public bool ShowsBatch => Hit.TracksExpiry;
    public ObservableCollection<BatchOption> Batches { get; } = new();
    [ObservableProperty] private BatchOption? selectedBatch;
    public string BatchText => SelectedBatch?.DisplayText ?? (Batches.Count == 0 ? "مفيش تشغيلات ليها رصيد هنا" : "اختار التشغيلة");
    [ObservableProperty] private int index;
    [ObservableProperty] private string quantityText = "1";
    public Quantity? Quantity => ScaledNumber.TryParse(QuantityText?.Trim(), 3, out var q) && q > 0 ? Domain.Common.Quantity.FromThousandths(q) : null;

    /// <summary>Fills the picker. A tracked item keeps the oldest-expiry batch preselected (the same order the list arrives in); an untracked one gets the single "بلا تشغيلة" option.</summary>
    public void SetBatches(IReadOnlyList<BatchOption> batches)
    {
        var keep = SelectedBatch?.Id;
        Batches.Clear();
        if (!ShowsBatch) Batches.Add(new BatchOption(Guid.Empty, "بلا تشغيلة", null, 0));
        else foreach (var b in batches) Batches.Add(b);
        SelectedBatch = Batches.FirstOrDefault(b => b.Id == keep) ?? Batches.FirstOrDefault();
        OnPropertyChanged(nameof(BatchText));
    }

    partial void OnSelectedBatchChanged(BatchOption? value) => OnPropertyChanged(nameof(BatchText));
}

/// <summary>Move stock between two warehouses (INV-07). Only meaningful when stock tracking is on. Quantities are in the item's base unit.</summary>
public sealed partial class StockTransferViewModel(IStockTransferGateway gateway, IProductSearch search, Func<DateTime>? clock = null) : ObservableObject
{
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    public ObservableCollection<WarehouseOption> Warehouses { get; } = new();
    /// <summary>The destination choices: every warehouse except the chosen source.</summary>
    public ObservableCollection<WarehouseOption> Destinations { get; } = new();
    public ObservableCollection<TransferLineViewModel> Lines { get; } = new();
    /// <summary>Stage 10.2: the posted transfers, newest first, so a wrong one can be voided from here.</summary>
    public ObservableCollection<PostedTransferRow> Posted { get; } = new();
    [ObservableProperty] private PostedTransferRow? selectedPosted;
    [ObservableProperty] private Alabed.Presentation.Core.Sales.VoidDialogViewModel? voidDialog;
    /// <summary>Stage 10.2: the transfer print preview. Null on a build without printing.</summary>
    public ITransferPrinter? Printer { get; set; }
    public ObservableCollection<ProductHit> Results { get; } = new();
    [ObservableProperty] private WarehouseOption? fromWarehouse;
    [ObservableProperty] private WarehouseOption? toWarehouse;
    [ObservableProperty] private string dateText = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private string newWarehouseName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TrackingOff))] private bool trackingOn = true;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool isError;
    public bool TrackingOff => !TrackingOn;
    private void Report(bool error, string text) { IsError = error; Message = text; }
    partial void OnSearchTextChanged(string value) { _ = SearchAsync(); }
    private bool rebuilding;
    partial void OnFromWarehouseChanged(WarehouseOption? value) { if (!rebuilding) { RebuildDestinations(); batchLoad = LoadBatchesAsync(); } }
    private void RebuildDestinations()
    {
        var keep = ToWarehouse?.Id;
        rebuilding = true;
        try
        {
            Destinations.Clear(); foreach (var w in Warehouses.Where(w => w.Id != FromWarehouse?.Id)) Destinations.Add(w);
            ToWarehouse = Destinations.FirstOrDefault(w => w.Id == keep);   // an explicit choice stays; it is dropped only when it became the source
        }
        finally { rebuilding = false; }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        DateText = DateOnly.FromDateTime(now()).ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
        TrackingOn = await gateway.IsTrackingAsync();
        if (!TrackingOn) { Report(true, "تحويل المخزون شغال بس لما تتبع المخزون يكون مفعّل. فعّله من الإعدادات الأول."); return; }
        await ReloadWarehousesAsync();
        if (Warehouses.Count < 2) Report(false, "محتاج مخزنين على الأقل. اكتب اسم المخزن التاني واضغط \"ضيف مخزن\".");
        await RefreshPostedAsync();
    }

    private async Task RefreshPostedAsync()
    {
        var keep = SelectedPosted?.Id;
        var rows = await gateway.ListAsync();
        Posted.Clear(); foreach (var r in rows) Posted.Add(r);
        SelectedPosted = Posted.FirstOrDefault(r => r.Id == keep);
    }

    /// <summary>Stage 10.2: prints the selected transfer with its batch breakdown, voided ones with their reason.</summary>
    [RelayCommand]
    public async Task PrintTransferAsync()
    {
        if (SelectedPosted is not { } row) { Report(true, "اختار التحويل اللي عايز تطبعه من اللستة الأول."); return; }
        if (Printer is null) { Report(true, "الطباعة مش متاحة على النسخة دي."); return; }
        try
        {
            var model = await gateway.TransferPrintModelAsync(row.Id);
            if (model is null) { Report(true, "التحويل مش موجود."); return; }
            Report(false, "");
            Printer.Show(model);
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    /// <summary>Stage 10.2: the same written-reason dialog the invoices use. A voided transfer keeps its number and shows the reason.</summary>
    [RelayCommand]
    public void OpenVoidTransferDialog()
    {
        if (SelectedPosted is not { } row) { Report(true, "اختار التحويل اللي عايز تلغيه من اللستة الأول."); return; }
        if (row.IsVoided) { Report(true, $"تحويل رقم {row.Number} ملغي بالفعل."); return; }
        var d = new Alabed.Presentation.Core.Sales.VoidDialogViewModel(row.Number, async reason =>
        {
            await gateway.VoidTransferAsync(row.Id, reason);
            Report(false, $"اتلغى تحويل رقم {row.Number}. الكميات رجعت لمخزن المصدر بنفس قيمتها، والسبب متسجّل.");
            await RefreshPostedAsync();
        });
        d.Closed += () => VoidDialog = null;
        VoidDialog = d;
    }

    private async Task ReloadWarehousesAsync()
    {
        var firstLoad = Warehouses.Count == 0;
        var keepFrom = FromWarehouse?.Id; var keepTo = ToWarehouse?.Id;
        var fresh = await gateway.WarehousesAsync();
        rebuilding = true;
        try
        {
            Warehouses.Clear(); foreach (var w in fresh) Warehouses.Add(w);
            // The source is what the user picked; on the first open it is the warehouse the data marks as main, else empty (must be chosen).
            FromWarehouse = firstLoad ? Warehouses.FirstOrDefault(w => w.IsMain) : Warehouses.FirstOrDefault(w => w.Id == keepFrom);
            Destinations.Clear(); foreach (var w in Warehouses.Where(w => w.Id != FromWarehouse?.Id)) Destinations.Add(w);
            ToWarehouse = Destinations.FirstOrDefault(w => w.Id == keepTo);
        }
        finally { rebuilding = false; }
    }

    [RelayCommand]
    public async Task AddWarehouseAsync()
    {
        if (string.IsNullOrWhiteSpace(NewWarehouseName)) { Report(true, "اكتب اسم المخزن الأول."); return; }
        if (Warehouses.Any(w => w.Name == NewWarehouseName.Trim())) { Report(true, "فيه مخزن بنفس الاسم ده."); return; }
        try { await gateway.AddWarehouseAsync(NewWarehouseName.Trim()); await ReloadWarehousesAsync(); Report(false, $"اتضاف مخزن \"{NewWarehouseName.Trim()}\"."); NewWarehouseName = ""; }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    /// <summary>Marks the chosen source warehouse as the main one (one explicit action; the previous main is replaced by the backend in one step).</summary>
    [RelayCommand]
    public async Task SetMainAsync()
    {
        if (FromWarehouse is null) { Report(true, "اختار المخزن اللي عايزه يبقى الرئيسي في خانة \"من مخزن\" الأول."); return; }
        if (FromWarehouse.IsMain) { Report(false, $"\"{FromWarehouse.Name}\" هو الرئيسي أصلا."); return; }
        var name = FromWarehouse.Name; var id = FromWarehouse.Id;
        try { await gateway.SetMainWarehouseAsync(id); await ReloadWarehousesAsync(); Report(false, $"\"{name}\" بقى المخزن الرئيسي."); }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }

    private async Task SearchAsync()
    {
        Results.Clear();
        if (string.IsNullOrWhiteSpace(SearchText)) return;
        foreach (var h in await search.SearchAsync(SearchText.Trim(), 8)) Results.Add(h);
    }

    [RelayCommand]
    public void AddProduct(ProductHit? hit)
    {
        if (hit is null) return;
        if (Lines.All(l => l.Hit.ProductId != hit.ProductId))
        { Lines.Add(new TransferLineViewModel(hit)); Renumber(); lastRemoved = null; HasUndo = false; batchLoad = LoadBatchesAsync(); }
        SearchText = ""; Results.Clear(); Report(false, "");
    }

    /// <summary>Stage 10.1: every line's picker is refilled for the current source warehouse, so a batch can never be offered from the wrong warehouse.</summary>
    private Task batchLoad = Task.CompletedTask;
    /// <summary>The picker fill in flight. Posting waits for it, so a tracked line is never submitted before its batches are known.</summary>
    public Task BatchesLoaded => batchLoad;
    private async Task LoadBatchesAsync()
    {
        if (FromWarehouse is not { } from) { foreach (var l in Lines) l.SetBatches([]); return; }
        foreach (var l in Lines)
        {
            try
            {
                l.SetBatches(await gateway.BatchesAsync(l.Hit.ProductId, from.Id));
                l.AvailableUnits = await gateway.SourceBalanceAsync(l.Hit.ProductId, from.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { l.SetBatches([]); l.AvailableUnits = -1m; }
        }
    }

    [RelayCommand]
    private void RemoveLine(TransferLineViewModel? l)
    {
        if (l is null) return;
        var at = Lines.IndexOf(l); if (at < 0) return;
        Lines.RemoveAt(at); Renumber();
        lastRemoved = (l, at); HasUndo = true;
        Report(false, $"اتشال \"{l.Name}\" من التحويل. تقدر تتراجع.");
    }

    private (TransferLineViewModel Line, int At)? lastRemoved;
    [ObservableProperty] private bool hasUndo;
    private void Renumber() { for (var i = 0; i < Lines.Count; i++) Lines[i].Index = i + 1; }

    /// <summary>Puts the last removed line back in its place with the quantity it had. One step; cleared by any other line change.</summary>
    [RelayCommand]
    public void UndoRemove()
    {
        if (lastRemoved is not { } r) return;
        lastRemoved = null; HasUndo = false;
        if (Lines.Any(x => x.Hit.ProductId == r.Line.Hit.ProductId)) { Report(true, "الصنف ده اتضاف تاني، مفيش داعي للتراجع."); return; }
        Lines.Insert(Math.Min(r.At, Lines.Count), r.Line); Renumber();
        Report(false, $"رجّعنا \"{r.Line.Name}\".");
    }

    [RelayCommand]
    public async Task TransferAsync()
    {
        var problems = new List<string>();
        if (!TrackingOn) problems.Add("فعّل تتبع المخزون من الإعدادات الأول.");
        if (FromWarehouse is null) problems.Add("اختار المخزن اللي هتحوّل منه.");
        else if (ToWarehouse is null) problems.Add("اختار المخزن اللي هتحوّل له.");
        else if (FromWarehouse.Id == ToWarehouse.Id) problems.Add("المخزنين لازم يبقوا مختلفين.");
        if (!Alabed.Grid.InputText.TryParseDate(DateText?.Trim(), out var date)) problems.Add("التاريخ لازم يكون بالشكل يوم/شهر/سنة، مثلا 27/11/2026.");
        if (Lines.Count == 0) problems.Add("ضيف صنف واحد على الأقل.");
        var bad = Lines.Where(l => l.Quantity is null).Select(l => l.Index).ToList();
        if (bad.Count > 0) problems.Add($"الكمية لازم تكون رقم أكبر من صفر في السطر {string.Join("، ", bad)}.");
        if (problems.Count > 0) { Report(true, string.Join(" ", problems)); return; }
        await batchLoad;   // a tracked line is never posted before its batches are loaded
        var noBatch = Lines.Where(l => l.ShowsBatch && l.SelectedBatch is null).Select(l => l.Index).ToList();
        if (noBatch.Count > 0) { Report(true, $"اختار التشغيلة في السطر {string.Join("، ", noBatch)}. الصنف ده متتبَّع بالصلاحية ومينفعش يتحوّل من غير تشغيلة ليها رصيد في المخزن المصدر."); return; }
        try
        {
            var number = await gateway.TransferAsync(date, FromWarehouse!.Id, ToWarehouse!.Id,
                Lines.Select(l => (l.Hit.ProductId, l.Quantity!.Value.ToUnits(), l.SelectedBatch is { IsNone: false } b ? b.Id : (Guid?)null)).ToList(),
                string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim());
            Report(false, $"اتحوّل {Lines.Count} صنف من {FromWarehouse.Name} إلى {ToWarehouse.Name} (تحويل رقم {number}).");
            Lines.Clear(); lastRemoved = null; HasUndo = false; Notes = "";
            await RefreshPostedAsync();
        }
        catch (DomainException ex) { Report(true, ReturnsText.Arabic(ex.Message)); }
    }
}
