using Alabed.Presentation.Core.Settings;
using Alabed.Presentation.Core.Transfers;
using Alabed.Printing;
using Alabed.Printing.Wpf;
using Alabed.Views;

namespace Alabed.Printing.Wpf;

/// <summary>
/// Stage 10.2: turns a stored transfer into paper. Maps the screen's print model to the Printing project's data
/// record (Printing does not know the Presentation layer) and opens the preview.
/// </summary>
public sealed class WpfTransferPrinter(WpfPrintService service, PrintSettingsState settings) : ITransferPrinter
{
    public void Show(TransferPrintModel model)
    {
        var data = new TransferPrintData(
            model.Number, model.Title, model.DateText, model.FromWarehouse, model.ToWarehouse,
            model.Lines.Select(l => new TransferPrintLine(l.Product, l.BatchNo, l.ExpiryText,
                TransferPrintText.Quantity(l.Quantity), l.Unit)).ToList(),
            model.ItemsCountText, model.Notes, model.IsVoided, model.VoidReason);

        var current = settings.Current;
        var window = new TransferPreviewWindow(data, current.ShopName, current.Details, service)
        {
            Owner = System.Windows.Application.Current?.MainWindow,
        };
        window.ShowDialog();
    }
}
