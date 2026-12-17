using Alabed.Domain.Common;
using Alabed.Presentation.Core.Sales;
using Alabed.Presentation.Core.Transfers;
using Shouldly;
using Xunit;

public class StockTransferSelectionTests
{
    sealed class FakeGateway(List<WarehouseOption> warehouses) : IStockTransferGateway
    {
        public int Transfers;
        public List<(Guid ProductId, decimal Quantity, Guid? BatchId)> LastLines = [];
        public Dictionary<Guid, List<BatchOption>> Batches = [];
        public Task<bool> IsTrackingAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<WarehouseOption>> WarehousesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WarehouseOption>>(warehouses.OrderBy(w => w.Name).ToList());
        public Task AddWarehouseAsync(string name, CancellationToken ct = default) { warehouses.Add(new WarehouseOption(Guid.NewGuid(), name)); return Task.CompletedTask; }
        public Task SetMainWarehouseAsync(Guid warehouseId, CancellationToken ct = default)
        { for (var i = 0; i < warehouses.Count; i++) warehouses[i] = warehouses[i] with { IsMain = warehouses[i].Id == warehouseId }; return Task.CompletedTask; }
        public Task<IReadOnlyList<BatchOption>> BatchesAsync(Guid productId, Guid fromWarehouseId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<BatchOption>>(Batches.TryGetValue(productId, out var b) ? b : []);
        public Task<decimal> SourceBalanceAsync(Guid productId, Guid warehouseId, CancellationToken ct = default) => Task.FromResult(12m);
        public Task<string> TransferAsync(DateOnly date, Guid fromId, Guid toId, IReadOnlyList<(Guid ProductId, decimal Quantity, Guid? BatchId)> lines, string? notes, CancellationToken ct = default)
        { Transfers++; LastLines = lines.ToList(); return Task.FromResult("T1"); }
        public List<PostedTransferRow> PostedRows = [];
        public List<(Guid Id, string Reason)> Voids = [];
        public Task<IReadOnlyList<PostedTransferRow>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<PostedTransferRow>>(PostedRows.ToList());
        public TransferPrintModel? PrintModel;
        public Task<TransferPrintModel?> TransferPrintModelAsync(Guid transferId, CancellationToken ct = default) => Task.FromResult(PrintModel);
        public Task VoidTransferAsync(Guid transferId, string reason, CancellationToken ct = default)
        {
            Voids.Add((transferId, reason));
            PostedRows = PostedRows.Select(r => r.Id == transferId ? r with { IsVoided = true, VoidReason = reason } : r).ToList();
            return Task.CompletedTask;
        }
    }
    sealed class NoSearch : IProductSearch
    {
        public Task<IReadOnlyList<ProductHit>> SearchAsync(string query, int take, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProductHit>>([]);
        public Task<ProductHit?> FindByBarcodeAsync(string barcode, CancellationToken ct = default) => Task.FromResult<ProductHit?>(null);
    }
    static readonly ProductHit Hit = new(Guid.NewGuid(), Guid.NewGuid(), "بلية", "قطعة");

    static (StockTransferViewModel vm, FakeGateway gw, WarehouseOption main, WarehouseOption other) Make(bool markMain)
    {
        var main = new WarehouseOption(Guid.NewGuid(), "الرئيسي", markMain);
        var other = new WarehouseOption(Guid.NewGuid(), "Branch");
        var gw = new FakeGateway([main, other]);
        return (new StockTransferViewModel(gw, new NoSearch(), () => new DateTime(2026, 11, 30, 10, 0, 0)), gw, main, other);
    }

    [Fact]
    public async Task Open_uses_the_marked_main_as_source_and_leaves_destination_empty()
    {
        var (vm, _, main, _) = Make(markMain: true);
        await vm.LoadAsync();
        vm.FromWarehouse.ShouldBe(main);
        vm.ToWarehouse.ShouldBeNull();
        vm.Destinations.ShouldNotContain(main);
    }

    [Fact]
    public async Task Open_without_a_marked_main_picks_nothing_and_refuses_to_post()
    {
        var (vm, gw, _, _) = Make(markMain: false);
        await vm.LoadAsync();
        vm.FromWarehouse.ShouldBeNull();      // never guessed from name or order
        vm.ToWarehouse.ShouldBeNull();
        vm.AddProduct(Hit);
        await vm.TransferAsync();
        vm.IsError.ShouldBeTrue(); gw.Transfers.ShouldBe(0);
    }

    [Fact]
    public async Task Adding_a_warehouse_keeps_both_explicit_choices()
    {
        var (vm, _, main, other) = Make(markMain: true);
        await vm.LoadAsync();
        vm.ToWarehouse = other;
        vm.NewWarehouseName = "Zeta";
        await vm.AddWarehouseAsync();
        vm.FromWarehouse.ShouldBe(main);
        vm.ToWarehouse.ShouldBe(other);
        vm.Destinations.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Choosing_the_destination_as_source_drops_it_from_destination_and_same_warehouse_is_refused()
    {
        var (vm, gw, main, other) = Make(markMain: true);
        await vm.LoadAsync();
        vm.ToWarehouse = other;
        vm.FromWarehouse = other;
        vm.ToWarehouse.ShouldBeNull();
        vm.Destinations.ShouldNotContain(other);
        vm.Destinations.ShouldContain(main);
        // a same-warehouse pair forced from outside is still refused at posting
        vm.ToWarehouse = other;
        vm.AddProduct(Hit);
        await vm.TransferAsync();
        vm.IsError.ShouldBeTrue(); vm.Message.ShouldContain("مختلفين"); gw.Transfers.ShouldBe(0);
    }

    [Fact]
    public async Task Line_shows_the_source_warehouse_balance_from_the_gateway()
    {
        // Premise change (stage 10.1): this test used to assert «غير متاح», because there was no per-warehouse
        // balance read behind the gateway at all. The gateway now answers it, so the line shows the real number.
        var (vm, _, _, _) = Make(markMain: true);
        await vm.LoadAsync();
        vm.AddProduct(Hit);
        await vm.BatchesLoaded;
        vm.Lines.Single().AvailableText.ShouldBe("12");
    }

    [Fact]
    public async Task Removing_a_line_can_be_undone_in_place_with_its_quantity()
    {
        var (vm, _, _, _) = Make(markMain: true);
        await vm.LoadAsync();
        var h2 = new ProductHit(Guid.NewGuid(), Guid.NewGuid(), "فرامل", "قطعة");
        vm.AddProduct(Hit); vm.AddProduct(h2);
        vm.Lines[0].QuantityText = "7";
        var first = vm.Lines[0];
        vm.RemoveLineCommand.Execute(first);
        vm.Lines.Count.ShouldBe(1); vm.HasUndo.ShouldBeTrue(); vm.Lines[0].Index.ShouldBe(1);
        vm.UndoRemoveCommand.Execute(null);
        vm.Lines.Count.ShouldBe(2); vm.Lines[0].ShouldBeSameAs(first); vm.Lines[0].QuantityText.ShouldBe("7");
        vm.Lines[1].Index.ShouldBe(2); vm.HasUndo.ShouldBeFalse();
        vm.UndoRemoveCommand.Execute(null);   // nothing left to undo, no change
        vm.Lines.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Set_main_moves_the_tag_keeps_the_source_pick_and_needs_a_source()
    {
        var (vm, _, main, other) = Make(markMain: true);
        await vm.LoadAsync();
        vm.FromWarehouse = null;
        await vm.SetMainAsync(); vm.IsError.ShouldBeTrue();
        vm.FromWarehouse = vm.Warehouses.Single(w => w.Id == other.Id);
        await vm.SetMainAsync(); vm.IsError.ShouldBeFalse();
        vm.Warehouses.Single(w => w.IsMain).Id.ShouldBe(other.Id);
        vm.FromWarehouse!.Id.ShouldBe(other.Id);          // the explicit pick survives the reload
        vm.Warehouses.Single(w => w.Id == main.Id).IsMain.ShouldBeFalse();
        vm.FromWarehouse.DisplayName.ShouldContain("الرئيسي");
        await vm.SetMainAsync(); vm.Message.ShouldContain("أصلا");   // already main, nothing changes
    }

    // ---- stage 10.1: the batch picker ----

    static readonly BatchOption Older = new(Guid.NewGuid(), "B-OLD", new DateOnly(2026, 12, 31), 5m);
    static readonly BatchOption Newer = new(Guid.NewGuid(), "B-NEW", new DateOnly(2027, 6, 30), 9m);
    static ProductHit Tracked => new(Guid.NewGuid(), Guid.NewGuid(), "لبن", "علبة", TracksExpiry: true);

    [Fact]
    public async Task A_tracked_item_offers_only_its_batches_and_preselects_the_oldest_expiry()
    {
        var (vm, gw, _, other) = Make(markMain: true);
        await vm.LoadAsync();
        vm.ToWarehouse = other;
        var tracked = Tracked;
        gw.Batches[tracked.ProductId] = [Older, Newer];   // the gateway hands them oldest-expiry first
        vm.AddProduct(tracked);
        await vm.BatchesLoaded;
        var line = vm.Lines[0];
        line.ShowsBatch.ShouldBeTrue();
        line.Batches.Select(b => b.BatchNo).ShouldBe(["B-OLD", "B-NEW"]);
        line.SelectedBatch!.Id.ShouldBe(Older.Id);        // oldest expiry, deterministic
        line.AvailableText.ShouldBe("12");                // the source balance is shown, not a placeholder
        line.QuantityText = "2";
        await vm.TransferAsync();
        vm.IsError.ShouldBeFalse();
        gw.LastLines.Single().BatchId.ShouldBe(Older.Id);
    }

    [Fact]
    public async Task An_untracked_item_shows_the_single_no_batch_option_and_posts_no_batch()
    {
        var (vm, gw, _, other) = Make(markMain: true);
        await vm.LoadAsync();
        vm.ToWarehouse = other;
        vm.AddProduct(Hit);
        await vm.BatchesLoaded;
        var line = vm.Lines[0];
        line.ShowsBatch.ShouldBeFalse();
        line.Batches.Count.ShouldBe(1);
        line.SelectedBatch!.IsNone.ShouldBeTrue();
        await vm.TransferAsync();
        vm.IsError.ShouldBeFalse();
        gw.LastLines.Single().BatchId.ShouldBeNull();
    }

    [Fact]
    public async Task A_tracked_item_with_no_batch_balance_in_the_source_refuses_instead_of_moving_pool_stock()
    {
        var (vm, gw, _, other) = Make(markMain: true);
        await vm.LoadAsync();
        vm.ToWarehouse = other;
        vm.AddProduct(Tracked);          // the fake returns no batches for it
        await vm.TransferAsync();
        vm.IsError.ShouldBeTrue();
        vm.Message.ShouldContain("التشغيلة");
        gw.Transfers.ShouldBe(0);
    }

    // ---- stage 10.2: void a posted transfer ----

    [Fact]
    public async Task A_posted_transfer_is_voided_from_the_list_with_a_written_reason_and_shows_it()
    {
        var (vm, gw, _, _) = Make(markMain: true);
        var id = Guid.NewGuid();
        gw.PostedRows = [new PostedTransferRow(id, "7", "10/12/2026", "الرئيسي ← Branch", false, null)];
        await vm.LoadAsync();
        vm.Posted.Count.ShouldBe(1);
        vm.Posted[0].StatusText.ShouldBe("مرحّل");
        vm.OpenVoidTransferDialog();
        vm.VoidDialog.ShouldBeNull();                       // nothing selected: no dialog, a message instead
        vm.IsError.ShouldBeTrue();
        vm.SelectedPosted = vm.Posted[0];
        vm.OpenVoidTransferDialog();
        vm.VoidDialog.ShouldNotBeNull();
        vm.VoidDialog!.Reason = "اتحوّل بالغلط";
        await vm.VoidDialog.ConfirmCommand.ExecuteAsync(null);
        gw.Voids.ShouldBe([(id, "اتحوّل بالغلط")]);
        vm.VoidDialog.ShouldBeNull();
        vm.Posted[0].StatusText.ShouldBe("ملغي — اتحوّل بالغلط");   // the reason is shown, not just a flag
        vm.OpenVoidTransferDialog();                        // a voided transfer is not offered again
        vm.VoidDialog.ShouldBeNull();
        vm.IsError.ShouldBeTrue();
    }

    // ---- stage 10.2: print a posted transfer ----

    sealed class RecordingPrinter : ITransferPrinter
    {
        public List<TransferPrintModel> Shown = [];
        public void Show(TransferPrintModel model) => Shown.Add(model);
    }

    [Fact]
    public async Task Printing_a_posted_transfer_needs_a_selection_and_shows_the_stored_model()
    {
        var (vm, gw, _, _) = Make(markMain: true);
        var printer = new RecordingPrinter();
        vm.Printer = printer;
        var id = Guid.NewGuid();
        gw.PostedRows = [new PostedTransferRow(id, "7", "10/12/2026", "الرئيسي ← Branch", false, null)];
        await vm.LoadAsync();
        await vm.PrintTransferCommand.ExecuteAsync(null);
        printer.Shown.ShouldBeEmpty();                      // nothing selected: no preview
        vm.IsError.ShouldBeTrue();
        vm.SelectedPosted = vm.Posted[0];
        gw.PrintModel = new TransferPrintModel("7", "تحويل بين المخازن", "10/12/2026", "الرئيسي", "Branch",
            [new TransferPrintLineModel("لبن", "B-OLD", "31/12/2026", 2m, "علبة")], 1, null, false, null);
        await vm.PrintTransferCommand.ExecuteAsync(null);
        printer.Shown.Count.ShouldBe(1);
        printer.Shown[0].Number.ShouldBe("7");
        printer.Shown[0].Lines[0].BatchNo.ShouldBe("B-OLD");
        vm.IsError.ShouldBeFalse();
    }
}
