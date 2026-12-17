namespace Alabed;

/// <summary>Windows save dialog for the report exports and the list-screen exports (starts in the app export folder).</summary>
public sealed class WpfReportSavePicker : Alabed.Presentation.Core.Reports.IReportSavePicker, Alabed.Presentation.Core.Common.IFileSavePicker
{
    public string? PickSavePath(string suggestedFileName, bool xlsx)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "احفظ التقرير",
            FileName = suggestedFileName,
            DefaultExt = xlsx ? ".xlsx" : ".csv",
            AddExtension = true,
            OverwritePrompt = true,
            Filter = xlsx ? "ملف Excel|*.xlsx" : "ملف CSV|*.csv",
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    /// <summary>Generic export dialog (D-UX-7/16): the suggested name follows the owner's rule and the dialog opens on the app export folder.</summary>
    public string? PickSavePath(string suggestedFileName, string filterLabel, string extension)
    {
        var ext = extension.TrimStart('.');
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "احفظ الملف",
            FileName = suggestedFileName,
            DefaultExt = "." + ext,
            AddExtension = true,
            OverwritePrompt = true,
            Filter = $"{filterLabel}|*.{ext}",
            InitialDirectory = Alabed.Presentation.Core.Common.ExportLocations.Root(
                AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }
}
