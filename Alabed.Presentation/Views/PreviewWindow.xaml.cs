using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Alabed.Printing;
using Alabed.Printing.Wpf;

namespace Alabed.Views;

public partial class PreviewWindow : Window
{
    private readonly InvoicePrintModel model;
    private readonly WpfPrintService service;
    private PaperKind paper;
    private IReadOnlyList<byte[]> pngs = [];

    public PreviewWindow(InvoicePrintModel model, WpfPrintService service)
    {
        this.model = model; this.service = service; paper = service.Paper;
        InitializeComponent();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };   // Esc closes the preview
        (paper switch { PaperKind.A4 => RbA4, PaperKind.Receipt80 => Rb80, _ => RbA5 }).IsChecked = true;
        Render();
    }

    private void OnPaper(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded && Pages is null) return;
        paper = RbA4.IsChecked == true ? PaperKind.A4 : Rb80.IsChecked == true ? PaperKind.Receipt80 : PaperKind.A5;
        service.RememberPaper(paper);
        Render();
    }

    private void Render()
    {
        if (Pages is null) return;
        try
        {
            Msg.Text = "";
            pngs = InvoicePrint.Pages(model, paper, WpfPrintService.FontName, WpfPrintService.DpiFor(paper));
            var dpi = WpfPrintService.DpiFor(paper);
            Pages.ItemsSource = pngs.Select(p =>
            {
                var b = new BitmapImage();
                using var ms = new MemoryStream(p);
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = ms; b.EndInit(); b.Freeze();
                return (BitmapSource)b;
            }).ToList();
        }
        catch (Exception ex) { Msg.Text = "المعاينة مقدرتش تتعمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }

    private void OnPrint(object sender, RoutedEventArgs e)
    {
        try
        {
            var doc = WpfPrintService.BuildDocument(pngs, WpfPrintService.DpiFor(paper));
            var dialog = new System.Windows.Controls.PrintDialog();
            if (dialog.ShowDialog() == true) { dialog.PrintDocument(doc.DocumentPaginator, $"فاتورة {model.Number}"); Close(); }
        }
        catch (Exception ex) { Msg.Text = "الطباعة مقدرتش تكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }

    private void OnPdf(object sender, RoutedEventArgs e)
    {
        // DEF-142: "فاتورة-{number} {yyyy-MM-dd h-mm ص/م}.pdf" from the invoice's own date+time; the dialog opens on the app export folder.
        var dlg = new SaveFileDialog
        {
            Filter = "PDF|*.pdf",
            FileName = model.FileStamp is { } stamp
                ? Alabed.Presentation.Core.Common.ExportLocations.FileName($"فاتورة-{model.Number}", stamp, "pdf")
                : $"فاتورة-{model.Number}.pdf",
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllBytes(dlg.FileName, InvoicePrint.Pdf(model, paper, WpfPrintService.FontName)); Msg.Text = ""; }
        catch (Exception ex) { Msg.Text = "الحفظ مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }
}
