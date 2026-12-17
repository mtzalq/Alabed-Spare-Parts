using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Alabed.Domain.Common;

namespace Alabed.Infrastructure.Persistence.Configurations;

/// <summary>PO-26 converters: Money and Quantity persist as integer columns (piastres / thousandths) on both providers.</summary>
public static class AlabedConverters
{
    public static readonly ValueConverter<Money, long> MoneyConverter =
        new(m => m.Piastres, v => Money.FromPiastres(v));

    public static readonly ValueConverter<Money?, long?> NullableMoneyConverter =
        new(m => m == null ? (long?)null : m.Value.Piastres,
            v => v == null ? (Money?)null : Money.FromPiastres(v.Value));

    public static readonly ValueConverter<Quantity, long> QuantityConverter =
        new(q => q.Thousandths, v => Quantity.FromThousandths(v));

    public static readonly ValueConverter<Quantity?, long?> NullableQuantityConverter =
        new(q => q == null ? (long?)null : q.Value.Thousandths,
            v => v == null ? (Quantity?)null : Quantity.FromThousandths(v.Value));
}
