using Alabed.Application.Abstractions;

/// <summary>Fixed UTC clock for fixture expectations. This does not choose the product's business timezone.</summary>
public sealed class WarehouseGateClock : ISystemClock
{
    public DateTime UtcNow => new(2026,11,30,10,0,0,DateTimeKind.Utc);
    public DateOnly Today => new(2026,11,30);
}
