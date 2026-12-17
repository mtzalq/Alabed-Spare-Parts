using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Application.Services;
using Alabed.Domain.Services;
using Alabed.Presentation.Core.Returns;
using Alabed.Presentation.Core.Transfers;

namespace Alabed.Composition;

public sealed class ScopedTreasuryTransferGateway(IServiceScopeFactory scopes) : ITreasuryTransferGateway
{
    public async Task<IReadOnlyList<PaymentMethodOption>> PaymentMethodsAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).Where(m => m.IsActive).Select(m => new PaymentMethodOption(m.Id, m.Name, m.IsCash, m.IsActive)).ToList();
    }

    public async Task<string> TransferAsync(DateOnly date, Guid fromId, Guid toId, decimal amountPounds, string? notes, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var svc = s.ServiceProvider.GetRequiredService<TreasuryTransferService>();
        var id = await svc.TransferAsync(date, fromId, toId, amountPounds, notes, ct);
        return (await svc.ListAsync(null, null, ct)).First(t => t.Id == id).Number ?? "";
    }

    public async Task<IReadOnlyList<TreasuryTransferRow>> ListAsync(DateOnly from, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var names = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListPaymentMethodsAsync(ct)).ToDictionary(m => m.Id, m => m.Name);
        return (await s.ServiceProvider.GetRequiredService<TreasuryTransferService>().ListAsync(from, null, ct))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt)
            .Select(t => new TreasuryTransferRow(t.Number ?? "", t.Date.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, System.Globalization.CultureInfo.InvariantCulture), names.GetValueOrDefault(t.FromMethodId, ""), names.GetValueOrDefault(t.ToMethodId, ""),
                Alabed.Presentation.Core.Sales.Fmt.Money(t.Amount), t.Notes)).ToList();
    }
}

public sealed class ScopedStockTransferGateway(IServiceScopeFactory scopes) : IStockTransferGateway
{
    public async Task<bool> IsTrackingAsync(CancellationToken ct = default)
    { using var s = scopes.CreateScope(); return await s.ServiceProvider.GetRequiredService<SettingsService>().TrackInventoryAsync(ct); }

    public async Task<IReadOnlyList<WarehouseOption>> WarehousesAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        await MainWarehouse.EnsureAnyAsync(s.ServiceProvider, ct);   // a warehouse exists; which one is main is the user's explicit choice
        return (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListWarehousesAsync(ct)).OrderBy(w => w.Name).Select(w => new WarehouseOption(w.Id, w.Name, w.IsMain)).ToList();
    }

    public async Task AddWarehouseAsync(string name, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<CatalogService>().CreateWarehouseAsync(name, ct); }

    public async Task SetMainWarehouseAsync(Guid warehouseId, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<CatalogService>().SetMainWarehouseAsync(warehouseId, ct); }

    public async Task<string> TransferAsync(DateOnly date, Guid fromId, Guid toId, IReadOnlyList<(Guid ProductId, decimal Quantity, Guid? BatchId)> lines, string? notes, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var id = await s.ServiceProvider.GetRequiredService<WarehouseTransferService>().TransferAsync(date, fromId, toId, lines.Select(l => new StockTransferLineInput(l.ProductId, l.Quantity, l.BatchId)).ToList(), notes, ct);
        return (await s.ServiceProvider.GetRequiredService<IStockTransferRepository>().ListAsync(ct)).FirstOrDefault(t => t.Id == id)?.Number ?? "";
    }

    /// <summary>
    /// Stage 10.1: the batches an expiry-tracked item still holds in the source warehouse, oldest expiry first.
    /// A batch balance is that batch's own movements replayed; a batch with nothing (or a negative) there is not offered.
    /// </summary>
    public async Task<IReadOnlyList<BatchOption>> BatchesAsync(Guid productId, Guid fromWarehouseId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var catalog = s.ServiceProvider.GetRequiredService<ICatalogRepository>();
        var product = await catalog.GetProductAsync(productId, ct);
        if (product is null || !product.TracksExpiry) return [];
        var stock = s.ServiceProvider.GetRequiredService<IStockRepository>();
        var movements = await stock.GetMovementsAsync(productId, fromWarehouseId, ct);
        var rows = new List<BatchOption>();
        foreach (var batch in await stock.ListBatchesAsync(productId, ct))
        {
            var onHand = StockLedger.Replay(movements.Where(m => m.BatchId == batch.Id)).QuantityOnHand;
            if (onHand.IsZero || onHand.IsNegative) continue;
            rows.Add(new BatchOption(batch.Id, batch.BatchNo, batch.ExpiryDate, onHand.ToUnits()));
        }
        return rows.OrderBy(r => r.ExpiryDate ?? DateOnly.MaxValue).ThenBy(r => r.BatchNo, StringComparer.Ordinal).ToList();
    }

    /// <summary>Stage 10.2: posted transfers, newest first, each with its voided state and the written reason.</summary>
    public async Task<IReadOnlyList<PostedTransferRow>> ListAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var names = (await s.ServiceProvider.GetRequiredService<ICatalogRepository>().ListWarehousesAsync(ct)).ToDictionary(w => w.Id, w => w.Name);
        return (await s.ServiceProvider.GetRequiredService<IStockTransferRepository>().ListAsync(ct))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt)
            .Select(t => new PostedTransferRow(t.Id, t.Number ?? "",
                t.Date.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, System.Globalization.CultureInfo.InvariantCulture),
                $"{names.GetValueOrDefault(t.FromWarehouseId, "")} ← {names.GetValueOrDefault(t.ToWarehouseId, "")}",
                t.IsVoided, t.VoidReason)).ToList();
    }

    public async Task VoidTransferAsync(Guid transferId, string reason, CancellationToken ct = default)
    { using var s = scopes.CreateScope(); await s.ServiceProvider.GetRequiredService<WarehouseTransferService>().VoidAsync(transferId, reason, ct); }

    /// <summary>Stage 10.2: the printed transfer, batch breakdown included. Read from the stored document, never from the screen's state.</summary>
    public async Task<TransferPrintModel?> TransferPrintModelAsync(Guid transferId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var sp = s.ServiceProvider;
        var transfer = await sp.GetRequiredService<IStockTransferRepository>().GetWithLinesAsync(transferId, ct);
        if (transfer is null) return null;
        var catalog = sp.GetRequiredService<ICatalogRepository>();
        var stock = sp.GetRequiredService<IStockRepository>();
        var warehouses = (await catalog.ListWarehousesAsync(ct)).ToDictionary(w => w.Id, w => w.Name);
        var units = (await catalog.ListUnitsAsync(ct)).ToDictionary(u => u.Id, u => u.Name);
        var lines = new List<TransferPrintLineModel>();
        foreach (var line in transfer.Lines.OrderBy(l => l.LineNo))
        {
            var product = await catalog.GetProductAsync(line.ProductId, ct);
            var batch = line.BatchId is { } bid ? await stock.GetBatchAsync(bid, ct) : null;
            lines.Add(new TransferPrintLineModel(
                product?.Name ?? "",
                batch?.BatchNo ?? TransferPrintText.NoBatch,
                batch is null ? "-" : TransferPrintText.Expiry(batch.ExpiryDate),
                line.BaseQuantity.ToUnits(),
                units.GetValueOrDefault(product?.BaseUnitId ?? Guid.Empty, "")));
        }
        return new TransferPrintModel(transfer.Number, "تحويل بين المخازن", TransferPrintText.Date(transfer.Date),
            warehouses.GetValueOrDefault(transfer.FromWarehouseId, ""), warehouses.GetValueOrDefault(transfer.ToWarehouseId, ""),
            lines, lines.Count, transfer.Notes, transfer.IsVoided, transfer.VoidReason);
    }

    /// <summary>The item's balance in one warehouse (every batch together), from the same movement replay every other balance uses.</summary>
    public async Task<decimal> SourceBalanceAsync(Guid productId, Guid warehouseId, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var stock = s.ServiceProvider.GetRequiredService<IStockRepository>();
        return StockLedger.Replay(await stock.GetMovementsAsync(productId, warehouseId, ct)).QuantityOnHand.ToUnits();
    }
}
