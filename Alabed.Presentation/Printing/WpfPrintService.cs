using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Alabed.Presentation.Core.Sales;
using Alabed.Printing;

namespace Alabed.Printing.Wpf;

/// <summary>
/// Last hop of the single print route: the QuestPDF document becomes PNG pages, the pages become a FixedDocument,
/// and Windows prints it (PO-18: the printer is only a paper size; no raw ports, no ESC/POS).
/// COMPILES ONLY. It has never run against a real printer or an XPS writer.
/// </summary>
public sealed class WpfPrintService(Alabed.Presentation.Core.Settings.PrintSettingsState settings) : IInvoicePrinter, Alabed.Presentation.Core.Help.IHelpPrinter, Alabed.Presentation.Core.Setup.IFirstRunHost, Alabed.Presentation.Core.Common.ITablePrinter
{
    public const string FontName = "Cairo";
    private static bool fontReady;
    /// <summary>Default paper from settings (A5 until the owner picks another). Picking one in the preview saves it.</summary>
    public PaperKind Paper => settings.Current.PaperKind;
    public async void RememberPaper(PaperKind p)
    {
        var key = p switch { PaperKind.A4 => "A4", PaperKind.Receipt80 => "R80", _ => "A5" };
        if (settings.Current.Paper == key) return;
        try { await settings.UpdateAsync(settings.Current with { Paper = key }); } catch (Exception) { /* the choice still applies to this preview */ }
    }

    public static int DpiFor(PaperKind p) => p == PaperKind.Receipt80 ? 203 : 300;

    public static void EnsureFont()
    {
        if (fontReady) return;
        var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Fonts/Cairo.ttf"))
            ?? throw new InvalidOperationException("خط Cairo مش موجود في البرنامج.");
        using var ms = new MemoryStream();
        res.Stream.CopyTo(ms); ms.Position = 0;
        InvoicePrint.RegisterFont(ms);
        fontReady = true;
    }

    public void Preview(InvoicePrintModel model)
    {
        EnsureFont();
        new Views.PreviewWindow(model, this) { Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();
    }

    public void PrintSilent(InvoicePrintModel model)
    {
        EnsureFont();
        var queue = LocalPrintServer.GetDefaultPrintQueue();   // throws when no default printer: the VM shows a clear message
        var doc = BuildDocument(InvoicePrint.Pages(model, Paper, FontName, DpiFor(Paper)), DpiFor(Paper));
        var dialog = new PrintDialog { PrintQueue = queue };
        dialog.PrintDocument(doc.DocumentPaginator, $"فاتورة {model.Number}");
    }

    /// <summary>F1 sheet: opens the Windows print dialog (a rarely printed page, so the owner picks the printer). COMPILES ONLY.</summary>
    public void PrintShortcutSheet(IReadOnlyList<Alabed.Presentation.Core.Help.ShortcutRow> rows, string shopName)
    {
        EnsureFont();
        var pages = ShortcutSheetPrint.Pages(rows.Select(r => (r.Key, r.Title)).ToList(), shopName, FontName, 300);
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() == true) dialog.PrintDocument(BuildDocument(pages, 300).DocumentPaginator, "ورقة الاختصارات");
    }

    /// <summary>Table reports (D-UX-11): preview window with print and save-PDF. COMPILES ONLY until a Windows run.</summary>
    public void PreviewTable(TablePrintModel model, string suggestedFileName)
    {
        EnsureFont();
        new Views.TablePreviewWindow(model, suggestedFileName) { Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();
    }

    /// <summary>Direct PDF save of a table report; the dialog starts in the app export folder. COMPILES ONLY until a Windows run.</summary>
    public string? SaveTablePdf(TablePrintModel model, string suggestedFileName)
    {
        EnsureFont();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "احفظ الملف",
            Filter = "PDF|*.pdf",
            FileName = suggestedFileName,
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        if (dlg.ShowDialog() != true) return null;
        File.WriteAllBytes(dlg.FileName, TablePrint.Pdf(model, FontName));
        return dlg.FileName;
    }

    public string? DefaultPrinterName()
    {
        try { return LocalPrintServer.GetDefaultPrintQueue().FullName; } catch (Exception) { return null; }
    }

    /// <summary>First-run test page: a small sample receipt with the shop header just typed, on the default printer. COMPILES ONLY.</summary>
    public void PrintTestPage(Alabed.Presentation.Core.Settings.PrintSettings s)
    {
        EnsureFont();
        var model = new InvoicePrintModel(s.ShopName, s.Details, "صفحة تجربة", "1", DateTime.Now.ToString(Alabed.Presentation.Core.Common.AppFormat.DatePattern, System.Globalization.CultureInfo.InvariantCulture),
            "عميل تجربة", "نقدي", [new PrintLine("صنف تجربة", "قطعة", "1", "10.00", "", "10.00")],
            "10.00", "0.00", "10.00", "10.00", "0.00", "فقط وقدره: عشرة جنيهات مصرية لا غير", FooterNote: "دي صفحة تجربة للطباعة. مش فاتورة.");
        var paper = s.PaperKind;
        var queue = LocalPrintServer.GetDefaultPrintQueue();
        var doc = BuildDocument(InvoicePrint.Pages(model, paper, FontName, DpiFor(paper)), DpiFor(paper));
        new PrintDialog { PrintQueue = queue }.PrintDocument(doc.DocumentPaginator, "صفحة تجربة");
    }

    public static FixedDocument BuildDocument(IReadOnlyList<byte[]> pngPages, int dpi)
    {
        var doc = new FixedDocument();
        foreach (var png in pngPages)
        {
            var bitmap = new BitmapImage();
            using (var ms = new MemoryStream(png))
            { bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = ms; bitmap.EndInit(); }
            bitmap.Freeze();
            var w = bitmap.PixelWidth * 96.0 / dpi; var h = bitmap.PixelHeight * 96.0 / dpi;
            var image = new System.Windows.Controls.Image { Source = bitmap, Width = w, Height = h, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var page = new FixedPage { Width = w, Height = h, Background = Brushes.White };
            page.Children.Add(image);
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            doc.Pages.Add(content);
        }
        return doc;
    }
}
