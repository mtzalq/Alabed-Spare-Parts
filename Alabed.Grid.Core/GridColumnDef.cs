namespace Alabed.Grid;

/// <summary>Data type of a grid column; drives formatting, alignment and editing.</summary>
public enum GridColumnType
{
    Text,
    Money,
    Quantity,
    Integer,
    Date,
    Boolean,
}

/// <summary>Footer aggregation for a column.</summary>
public enum GridAggregate
{
    None,
    Sum,
    Count,
    Average,
}

/// <summary>
/// Declarative definition of one grid column. Screen-agnostic: the same definition
/// feeds the WPF grid, the Excel/PDF export and the print layout, so what the user
/// sees is what prints.
///
/// PO-26: money and quantity values are always integer minor units (money in
/// piastres, quantity in thousandths). The grid never does its own decimal math;
/// it formats and totals the integers it is given, using <see cref="Scale"/>.
/// </summary>
public sealed record GridColumnDef
{
    /// <summary>Stable machine key, e.g. "ItemName". Never shown to the user.</summary>
    public required string Key { get; init; }

    /// <summary>Arabic header shown in the grid, exports and print.</summary>
    public required string Header { get; init; }

    public GridColumnType Type { get; init; } = GridColumnType.Text;

    /// <summary>Column width in device-independent pixels.</summary>
    public double Width { get; init; } = 120;

    public bool IsVisible { get; init; } = true;

    /// <summary>Editable columns take part in keyboard entry (invoice lines).</summary>
    public bool IsEditable { get; init; }

    public GridAggregate Aggregate { get; init; } = GridAggregate.None;

    /// <summary>Optional custom format string; overrides the type default.</summary>
    public string? StringFormat { get; init; }

    /// <summary>
    /// Fraction digits of the stored integer minor units: 2 for money (piastres),
    /// 3 for quantity (thousandths), 0 otherwise. Defaults from <see cref="Type"/>
    /// when left at zero for Money/Quantity.
    /// </summary>
    public int Scale { get; init; }

    /// <summary>Effective scale, applying the type default when not set explicitly.</summary>
    public int EffectiveScale => Scale != 0 ? Scale : Type switch
    {
        GridColumnType.Money => 2,
        GridColumnType.Quantity => 3,
        _ => 0,
    };

    /// <summary>Effective .NET-style format description (documentation/export hint).</summary>
    public string DefaultFormat => StringFormat ?? Type switch
    {
        GridColumnType.Money => "#,##0.00",
        GridColumnType.Quantity => "#,##0.###",
        GridColumnType.Integer => "#,##0",
        GridColumnType.Date => "yyyy-MM-dd",
        _ => string.Empty,
    };
}
