using Alabed.Application.Services;
using Alabed.Domain.Common;
using Alabed.Presentation.Core.Common;
using Alabed.Presentation.Core.Sales;
namespace Alabed.Composition;
internal static class AccountingHistoryDisplay
{
    public static AccountingEventLine Row(AccountingRevenueRow r) => new(AppFormat.Date(r.Date), r.Kind switch {
        DocumentKind.SalesInvoice => "فاتورة بيع", DocumentKind.SalesReturn => "مرتجع بيع", DocumentKind.PurchaseReturn => "مرتجع شراء", _ => "مستند"
    }, r.Number ?? "بدون رقم", r.IsCancellation ? "إلغاء" : r.IsVoided ? "أصل مستند اتلغى لاحقًا" : "أصل المستند", Fmt.Money(r.Amount), r.ApproximateDate ? "تاريخ تقريبي" : "تاريخ المستند");
    public static string Approximate(int count) => $"تنبيه: {count} حركة قديمة بتاريخ عمل تقريبي. راجع المستندات الأصلية قبل الاعتماد على توزيع الأيام.";
    public static string Unknown(int count) => $"تنبيه: {count} حركة قديمة مش ممكن ننسب تأثيرها للأصناف بدقة. راجع سجل المستندات بجانب إجمالي الأصناف.";
}
