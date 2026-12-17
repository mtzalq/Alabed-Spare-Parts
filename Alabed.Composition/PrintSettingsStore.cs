using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Abstractions;
using Alabed.Domain.Entities.Settings;
using Alabed.Presentation.Core.Settings;

namespace Alabed.Composition;

/// <summary>Print settings in the DB settings table. One scope per call; the unit of work saves.</summary>
public sealed class PrintSettingsStore(IServiceScopeFactory scopes) : IPrintSettingsStore
{
    private const string Shop = "Print.ShopName", Addr = "Print.Address", Phone = "Print.Phone", Paper = "Print.Paper", Silent = "Print.SilentOnPost", BackupDir = "Backup.Folder", SetupFlag = "Setup.Done";

    public async Task<PrintSettings> LoadAsync(CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var repo = s.ServiceProvider.GetRequiredService<ISettingsRepository>();
        async Task<string?> Get(string k) => (await repo.GetAsync(k, ct))?.Value;
        var d = PrintSettings.Default;
        var shop = await Get(Shop);
        var paper = await Get(Paper);
        return new PrintSettings(
            string.IsNullOrWhiteSpace(shop) ? d.ShopName : shop,
            await Get(Addr) ?? "", await Get(Phone) ?? "",
            paper is "A4" or "R80" or "A5" ? paper : d.Paper,
            bool.TryParse(await Get(Silent), out var b) && b,
            await Get(BackupDir) ?? "", bool.TryParse(await Get(SetupFlag), out var sd) && sd);
    }

    public async Task SaveAsync(PrintSettings v, CancellationToken ct = default)
    {
        using var s = scopes.CreateScope();
        var repo = s.ServiceProvider.GetRequiredService<ISettingsRepository>();
        await repo.SetAsync(new AppSetting(Shop, v.ShopName), ct);
        await repo.SetAsync(new AppSetting(Addr, v.Address), ct);
        await repo.SetAsync(new AppSetting(Phone, v.Phone), ct);
        await repo.SetAsync(new AppSetting(Paper, v.Paper), ct);
        await repo.SetAsync(new AppSetting(Silent, v.SilentPrintOnPost ? "true" : "false"), ct);
        await repo.SetAsync(new AppSetting(BackupDir, v.BackupFolder), ct);
        await repo.SetAsync(new AppSetting(SetupFlag, v.SetupDone ? "true" : "false"), ct);
        await s.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(ct);
    }
}
