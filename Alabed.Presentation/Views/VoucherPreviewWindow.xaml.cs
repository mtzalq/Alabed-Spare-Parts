using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Alabed.Printing;
using Alabed.Printing.Wpf;

namespace Alabed.Views;

/// <summary>
/// Stage 9 (D17): preview of a printed receipt/payment voucher. Same flow as the invoice preview: pages rendered
/// from the print engine, then print or save as PDF. Nothing here decides the content - the voucher model does.
/// </summary>
public partial class VoucherPreviewWindow : Window
{
    private readonly VoucherPrintModel data;
    private readonly WpfPrintService service;
    private IReadOnlyList<byte[]> pngs = [];

    public VoucherPreviewWindow(VoucherPrintModel data, WpfPrintService service)
    {
        this.data = data; this.service = service;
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
            pngs = VoucherPrint.Pages(data, paper, WpfPrintService.FontName, WpfPrintService.DpiFor(paper));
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
            FileName = $"{data.Title}-{data.Number ?? "سند"}.pdf",
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllBytes(dlg.FileName, VoucherPrint.Pdf(data, service.Paper, WpfPrintService.FontName)); Msg.Text = ""; }
        catch (Exception ex) { Msg.Text = "الحفظ مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }
}
