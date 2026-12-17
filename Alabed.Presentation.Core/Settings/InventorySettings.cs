namespace Alabed.Presentation.Core.Settings;

/// <summary>INV-01: the shop-wide stock tracking switch. On: sales move stock from the main warehouse and the count screen opens. Selling below zero is allowed with a warning.</summary>
public interface IInventorySettings
{
    Task<bool> IsTrackingAsync(CancellationToken ct = default);
    Task SetTrackingAsync(bool on, CancellationToken ct = default);
}
