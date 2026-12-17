using Alabed.Grid;

namespace Alabed.Grid.Presentation;

public enum EntryKey
{
    Enter,
    ShiftEnter,
    Tab,
    ShiftTab,
    Escape,
}

/// <summary>
/// Pure keyboard-navigation model for fast invoice-line entry, the cashier flow.
/// Entry order is the editable columns in display order; on screen this reads
/// right-to-left, but the logical sequence is identical. The WPF layer binds key
/// events to <see cref="Handle"/> and moves focus to (<see cref="Row"/>,
/// <see cref="CurrentColumn"/>). Testable without a UI.
/// </summary>
public sealed class InvoiceEntryNavigator
{
    private readonly IReadOnlyList<GridColumnDef> entryColumns;

    public int Row { get; private set; }

    /// <summary>Index into the editable-columns sequence.</summary>
    public int ColumnIndex { get; private set; }

    /// <summary>Current number of lines; grows when entry runs past the last row.</summary>
    public int RowCount { get; private set; }

    public bool EditingCancelled { get; private set; }

    public InvoiceEntryNavigator(IReadOnlyList<GridColumnDef> columns, int rowCount)
    {
        entryColumns = columns.Where(c => c.IsEditable).ToList();
        if (entryColumns.Count == 0)
        {
            throw new ArgumentException("At least one editable column is required.", nameof(columns));
        }

        RowCount = rowCount;
    }

    public GridColumnDef CurrentColumn => entryColumns[ColumnIndex];

    /// <summary>Returns true when focus moved onto a newly appended row.</summary>
    public bool Handle(EntryKey key)
    {
        EditingCancelled = false;
        switch (key)
        {
            case EntryKey.Enter:
            case EntryKey.Tab:
                return MoveNext();
            case EntryKey.ShiftEnter:
            case EntryKey.ShiftTab:
                MovePrevious();
                return false;
            case EntryKey.Escape:
                EditingCancelled = true;
                return false;
            default:
                return false;
        }
    }

    private bool MoveNext()
    {
        if (ColumnIndex < entryColumns.Count - 1)
        {
            ColumnIndex++;
            return false;
        }

        ColumnIndex = 0;
        if (Row < RowCount - 1)
        {
            Row++;
            return false;
        }

        Row++;
        RowCount++;
        return true;
    }

    private void MovePrevious()
    {
        if (ColumnIndex > 0)
        {
            ColumnIndex--;
            return;
        }

        if (Row > 0)
        {
            Row--;
            ColumnIndex = entryColumns.Count - 1;
        }
    }
}
