using Alabed.Domain.Common;

namespace Alabed.Presentation.Core.Dashboard;

/// <summary>
/// The four figures the profit card shows for one period. Net is derived here so the card always ties out:
/// sales - returns - cost of goods sold - expenses (owner formula, Dec 9).
/// </summary>
public sealed record ProfitFigures(Money Sales, Money Returns, Money CostOfGoodsSold, Money Expenses)
{
    public static readonly ProfitFigures Empty = new(Money.Zero, Money.Zero, Money.Zero, Money.Zero);

    public Money Net => Sales - Returns - CostOfGoodsSold - Expenses;

    public bool IsEmpty => Sales.Piastres == 0 && Returns.Piastres == 0 && CostOfGoodsSold.Piastres == 0 && Expenses.Piastres == 0;
}

/// <summary>One period in the "last periods" strip of the card.</summary>
public sealed record ProfitHistoryPoint(DateOnly From, DateOnly To, Money NetProfit);

/// <summary>
/// TEMPORARY contract for the profit card, shaped so the backend's own profit service can replace it:
/// the card asks for a date range and gets the four figures for that range and for the same-length range
/// right before it, plus how many items in the range had no recorded cost (those are marked "غير محسوب"
/// and never counted at 100% profit).
/// </summary>
public sealed record ProfitCardData(
    DateOnly From,
    DateOnly To,
    ProfitFigures Current,
    ProfitFigures Previous,
    int UnknownCostItemCount = 0,
    int ApproximateDateRows = 0,
    IReadOnlyList<ProfitHistoryPoint>? History = null);

/// <summary>The four shortcuts above the card.</summary>
public enum ProfitPeriodPreset { CurrentMonth, LastMonth, Last30Days, ThisYear }

public interface IProfitCardGateway
{
    Task<ProfitCardData> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
}
