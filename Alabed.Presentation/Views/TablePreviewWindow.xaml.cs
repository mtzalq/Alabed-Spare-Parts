using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Alabed.Printing;
using Alabed.Printing.Wpf;

namespace Alabed.Views;

/// <summary>Preview of a plain table report (D-UX-11): the exact pages that print, with طباعة and حفظ PDF. Esc closes.</summary>
public partial class TablePreviewWindow : Window
{
    private const int Dpi = 300;
    private readonly TablePrintModel model;
    private readonly string suggestedFileName;
    private IReadOnlyList<byte[]> pngs = [];

    public TablePreviewWindow(TablePrintModel model, string suggestedFileName)
    {
        this.model = model; this.suggestedFileName = suggestedFileName;
        InitializeComponent();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };   // Esc closes the preview
        try
        {
            pngs = TablePrint.Pages(model, WpfPrintService.FontName, Dpi);
            Pages.ItemsSource = pngs.Select(p =>
            {
                var b = new BitmapImage();
                using var ms = new MemoryStream(p);
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = ms; b.EndInit(); b.Freeze();
                return (System.Windows.Media.ImageSource)b;
            }).ToList();
        }
        catch (Exception ex) { Msg.Text = "المعاينة مقدرتش تتعمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }

    private void OnPrint(object sender, RoutedEventArgs e)
    {
        try
        {
            var doc = WpfPrintService.BuildDocument(pngs, Dpi);
            var dialog = new System.Windows.Controls.PrintDialog();
            if (dialog.ShowDialog() == true) { dialog.PrintDocument(doc.DocumentPaginator, model.Title); Close(); }
        }
        catch (Exception ex) { Msg.Text = "الطباعة مقدرتش تكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }

    private void OnPdf(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "PDF|*.pdf",
            FileName = suggestedFileName,
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllBytes(dlg.FileName, TablePrint.Pdf(model, WpfPrintService.FontName)); Msg.Text = ""; }
        catch (Exception ex) { Msg.Text = "الحفظ مقدرش يكمل" + Alabed.Presentation.Core.Returns.ReturnsText.Detail(ex.Message); }
    }
}
