namespace Alabed;

/// <summary>Windows file-open dialog for the items import.</summary>
public sealed class WpfItemsFilePicker : Alabed.Presentation.Core.Import.IItemsFilePicker
{
    public string? PickItemsFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "اختار ملف أسماء الأصناف", Filter = "ملفات الأصناف|*.txt;*.csv;*.xlsx|الكل|*.*" };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }
}
