using System.Printing;
using Alabed.Presentation.Core.Vouchers;
using Alabed.Printing;
using Alabed.Views;

namespace Alabed.Printing.Wpf;

/// <summary>
/// Stage 11.2 (D17): turns the voucher print model into a preview or paper. The model carries the shop name, the
/// amount in words and the balance note, so nothing is decided here.
/// </summary>
public sealed class WpfVoucherPrinter(WpfPrintService service) : IVoucherPrinter
{
    public void Preview(VoucherPrintModel model)
    {
        WpfPrintService.EnsureFont();
        new VoucherPreviewWindow(model, service) { Owner = System.Windows.Application.Current?.MainWindow }.ShowDialog();
    }

    public void PrintSilent(VoucherPrintModel model)
    {
        WpfPrintService.EnsureFont();
        var queue = LocalPrintServer.GetDefaultPrintQueue();   // throws when there is no default printer: the screen says so
        var dpi = WpfPrintService.DpiFor(service.Paper);
        var doc = WpfPrintService.BuildDocument(VoucherPrint.Pages(model, service.Paper, WpfPrintService.FontName, dpi), dpi);
        var dialog = new System.Windows.Controls.PrintDialog { PrintQueue = queue };
        dialog.PrintDocument(doc.DocumentPaginator, $"{model.Title} {model.Number}");
    }
}
