namespace Alabed.Presentation.Core.Common;

public sealed record AccountingEventLine(string DateText, string KindText, string Number, string Effect, string AmountText, string Accuracy);
public sealed record ReportHistorySection(string Title, IReadOnlyList<AccountingEventLine> Rows);
