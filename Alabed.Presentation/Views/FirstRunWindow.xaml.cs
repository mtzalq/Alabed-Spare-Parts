using System.Windows;
using Alabed.Presentation.Core.Setup;

namespace Alabed.Views;

public partial class FirstRunWindow : Window
{
    private FirstRunViewModel? vm;
    public FirstRunWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => { if (vm is not null) vm.Completed -= Close; vm = e.NewValue as FirstRunViewModel; if (vm is not null) vm.Completed += Close; };
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "اختار فولدر النسخ الاحتياطي" };
        if (dlg.ShowDialog(this) == true && vm is not null) vm.BackupFolder = dlg.FolderName;
    }
}
