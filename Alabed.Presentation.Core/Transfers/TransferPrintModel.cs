using System.Globalization;
using Alabed.Domain.Common;

namespace Alabed.Presentation.Core.Transfers;

/// <summary>One transferred line as the paper shows it: the item, the batch it moved, and the quantity.</summary>
public sealed record TransferPrintLineModel(string Product, string BatchNo, string ExpiryText, decimal Quantity, string Unit);

/// <summary>
/// Stage 10.2: what a printed warehouse transfer says, built from the stored transfer so paper and preview cannot
/// disagree. The batch breakdown (number, expiry, quantity per line) is the point of the document.
/// </summary>
public sealed record TransferPrintModel(
    string? Number,
    string Title,
    string DateText,
    string FromWarehouse,
    string ToWarehouse,
    IReadOnlyList<TransferPrintLineModel> Lines,
    int ItemCount,
    string? Notes,
    bool IsVoided,
    string? VoidReason)
{
    public string ItemsCountText => ItemCount.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Shows the transfer print preview. Null on a build without printing.</summary>
public interface ITransferPrinter
{
    void Show(TransferPrintModel model);
}

/// <summary>Formatting shared by the screen and the print model, so a quantity never reads two ways.</summary>
public static class TransferPrintText
{
    public static string Quantity(decimal units) => units.ToString("#,##0.###", CultureInfo.InvariantCulture);
    public static string Date(DateOnly date) => date.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, CultureInfo.InvariantCulture);
    public static string Expiry(DateOnly? expiry) => expiry is { } d ? Date(d) : "-";
    public static string NoBatch => "بلا تشغيلة";
}
