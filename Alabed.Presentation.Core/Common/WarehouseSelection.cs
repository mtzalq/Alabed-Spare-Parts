using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Alabed.Presentation.Core.Transfers;
namespace Alabed.Presentation.Core.Common;

public sealed partial class WarehouseSelection : ObservableObject
{
    public IStockTransferGateway? Gateway { get; set; }
    public Action? OpenManagement { get; set; }
    public ObservableCollection<WarehouseOption> Options { get; } = new();
    [ObservableProperty] private WarehouseOption? selected;
    [ObservableProperty] private bool isLocked;
    private Guid? retainedId;
    private bool initialized;
    public Guid? Id => Selected?.Id ?? retainedId;
    public void Restore(Guid? id) { Selected = Options.FirstOrDefault(w => w.Id == id); retainedId = id; initialized = true; }
    public void NewDocument() { retainedId = null; initialized = false; Selected = Options.FirstOrDefault(w => w.IsMain); initialized = false; IsLocked = false; }
    partial void OnSelectedChanged(WarehouseOption? value) { retainedId = value?.Id; initialized = true; }
    public async Task LoadAsync()
    {
        if (Gateway is null) return;
        var id = Id; var wasInitialized = initialized;
        var rows = await Gateway.WarehousesAsync();
        Options.Clear(); foreach (var w in rows) Options.Add(w);
        Selected = wasInitialized ? Options.FirstOrDefault(w => w.Id == id) : Options.FirstOrDefault(w => w.IsMain);
        if (Selected is null && id is not null) retainedId = id;
        initialized = true;
    }
    [RelayCommand] private void Manage() => OpenManagement?.Invoke();
}
