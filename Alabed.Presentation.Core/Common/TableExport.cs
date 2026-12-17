using Alabed.Printing;

namespace Alabed.Presentation.Core.Common;

/// <summary>Save dialog for any exported file. Starts in the app export folder. Returns the chosen full path, or null when the user cancels.</summary>
public interface IFileSavePicker
{
    string? PickSavePath(string suggestedFileName, string filterLabel, string extension);
}

/// <summary>Preview, print and PDF for a plain table. QuestPDF needs the bundled app font, which is a WPF-side concern.</summary>
public interface ITablePrinter
{
    /// <summary>Preview window with print and save-PDF buttons; the suggested name feeds the PDF save.</summary>
    void PreviewTable(TablePrintModel model, string suggestedFileName);
    /// <summary>Save the table as a PDF with a dialog that starts in the export folder. Returns the saved path, null when cancelled.</summary>
    string? SaveTablePdf(TablePrintModel model, string suggestedFileName);
}
