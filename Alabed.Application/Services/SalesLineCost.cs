using Alabed.Domain.Common;
using Alabed.Domain.Entities.Stock;
namespace Alabed.Application.Services;

/// <summary>Candidate convention: latest issue layer first. A partial layer takes a rounded
/// share of its remaining value; the final piece takes the exact remainder. Never mutate history.</summary>
internal static class SalesLineCost
{
    public const string AmbiguousMessage = "تكلفة السطر القديم مش مرتبطة بسطر محدد، مينفعش نغيّر كميته بأمان. راجع بيانات الفاتورة الأول.";
    public sealed record Portion(Guid LayerId, Quantity Quantity, Money? UnitCost, Money? Amount);
    public static IReadOnlyList<Portion> Allocate(IReadOnlyList<StockMovement> movements, Guid invoiceId, Guid lineId, Quantity quantity)
    {
        var invoiceRows = movements.Where(m => m.SourceDocType == DocumentKind.SalesInvoice && m.SourceDocId == invoiceId).ToList();
        if (invoiceRows.Any(m => m.SourceLineId is null)) throw new DomainException(AmbiguousMessage);
        var layers = invoiceRows.Where(m => m.SourceLineId == lineId && m.MovementType == StockMovementType.SaleIssue && m.CostLayerId is null)
            .OrderByDescending(m => m.Date).ThenByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).ToList();
        long wanted = quantity.Thousandths;
        var result = new List<Portion>();
        foreach (var issue in layers)
        {
            var changes = movements.Where(m => m.CostLayerId == issue.Id).ToList();
            var remainingQty = -issue.BaseQuantity.Thousandths - changes.Sum(m => m.BaseQuantity.Thousandths);
            if (remainingQty <= 0) continue;
            var take = Math.Min(wanted, remainingQty);
            Money? value = null;
            if (issue.UnitCost is not null && changes.All(m => m.UnitCost is not null))
            {
                var remainingValue = -(issue.CostAmount ?? issue.UnitCost.Value.Times(issue.BaseQuantity)).Piastres
                    - changes.Sum(m => (m.CostAmount ?? m.UnitCost!.Value.Times(m.BaseQuantity)).Piastres);
                value = Money.FromPiastres(take == remainingQty ? remainingValue :
                    (long)Math.Round(remainingValue * (decimal)take / remainingQty, 0, MidpointRounding.AwayFromZero));
            }
            result.Add(new Portion(issue.Id, Quantity.FromThousandths(take), issue.UnitCost, value));
            wanted -= take;
            if (wanted == 0) break;
        }
        if (wanted != 0) throw new DomainException(AmbiguousMessage);
        return result;
    }
}
