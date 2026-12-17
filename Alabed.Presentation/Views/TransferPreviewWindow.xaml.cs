using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Alabed.Printing;
using Alabed.Printing.Wpf;

namespace Alabed.Views;

/// <summary>
/// Stage 10.2: preview of a printed warehouse transfer. Same flow as the voucher and invoice previews: pages
/// rendered from the print engine, then print or save as PDF. Nothing here decides the content - the model does.
/// </summary>
public partial class TransferPreviewWindow : Window
{
    private readonly TransferPrintData data;
    private readonly WpfPrintService service;
    private readonly string shopName, shopDetails;
    private IReadOnlyList<byte[]> pngs = [];

    public TransferPreviewWindow(TransferPrintData data, string shopName, string shopDetails, WpfPrintService service)
    {
        this.data = data; this.shopName = shopName; this.shopDetails = shopDetails; this.service = service;
        InitializeComponent();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        Render();
    }

    private void Render()
    {
        try
        {
            Msg.Text = "";
            var paper = service.Paper;
            pngs = TransferPrint.Pages(data, paper, shopName, shopDetails, WpfPrintService.FontName, WpfPrintService.DpiFor(paper));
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
            var doc = WpfPrintService.BuildDocument(pngs, WpfPrintService.DpiFor(service.Paper));
            var dialog = new System.Windows.Controls.PrintDialog();
            if (dialog.ShowDialog() == true) { dialog.PrintDocument(doc.DocumentPaginator, $"{data.Title} {data.Number}"); Close(); }
        }
        catch (Exception ex) { Msg.Text = "الطباعة مقدرتش تكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "PDF|*.pdf",
            FileName = $"{data.Title}-{data.Number ?? "تحويل"}.pdf",
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllBytes(dlg.FileName, TransferPrint.Pdf(data, service.Paper, shopName, shopDetails, WpfPrintService.FontName)); Msg.Text = ""; }
        catch (Exception ex) { Msg.Text = "الحفظ مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }
}
