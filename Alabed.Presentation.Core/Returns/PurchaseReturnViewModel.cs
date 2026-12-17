using Alabed.Application;

namespace Alabed.Presentation.Core.Returns;

/// <summary>Supplier return (RET-03/04): same flow as the sales return, against a posted purchase invoice. Goods go back to the supplier; the supplier balance or a cash refund settles it.</summary>
public sealed class PurchaseReturnViewModel(ISalesReturnGateway gateway, Func<DateTime>? clock = null) : SalesReturnViewModel(gateway, clock)
{
    public override string ScreenTitle => "مرتجع مشتريات (للمورد)";
    public override string PartyLabel => "المورد";
    public override string CreditLabel => "خصم من حساب المورد";
    protected override string CreditDone => "وخصم من حساب المورد.";
    protected override string VoidedStockText => "الأصناف رجعت داخلة المخزن";
    protected override string VoidedBalanceText => " وحساب المورد رجع زي ما كان.";
    protected override string NotFoundText(string number) => $"مفيش فاتورة شراء مترحّلة برقم {number}. اتأكد من رقم فاتورتنا (مش رقم فاتورة المورد).";
}
