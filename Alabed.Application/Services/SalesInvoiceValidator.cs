using Alabed.Domain.Common;
using Alabed.Domain.Entities.Invoices;

namespace Alabed.Application.Services;

/// <summary>
/// SAL-17: an invoice cannot be posted empty or with a zero price or zero quantity line.
/// Validation aggregates EVERY problem into one message that lists all offending lines
/// together (T-SAL-17a). The UI calls Validate live; posting calls ThrowIfInvalid.
/// </summary>
public static class SalesInvoiceValidator
{
    public static IReadOnlyList<string> Validate(SalesInvoice invoice)
    {
        var errors = new List<string>();

        if (invoice.Lines.Count == 0)
            errors.Add("الفاتورة بدون أصناف: أضف صنفا واحدا على الأقل قبل الحفظ.");

        foreach (var line in invoice.Lines)
        {
            if (line.Quantity.IsZero)
                errors.Add($"السطر {line.LineNo} ({line.ProductName}): الكمية صفر - أدخل كمية أكبر من صفر.");
            if (line.UnitPrice.IsZero)
                errors.Add($"السطر {line.LineNo} ({line.ProductName}): السعر صفر - أدخل سعرا أكبر من صفر.");
        }

        return errors;
    }

    public static void ThrowIfInvalid(SalesInvoice invoice)
    {
        var errors = Validate(invoice);
        if (errors.Count > 0)
            throw new DomainException("لا يمكن حفظ الفاتورة:\n" + string.Join('\n', errors));
    }
}
