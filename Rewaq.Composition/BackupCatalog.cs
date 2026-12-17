using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rewaq.Infrastructure.Persistence;
using Rewaq.Presentation.Core.Restore;
using Rewaq.Presentation.Core.Settings;

namespace Rewaq.Composition;

/// <summary>Backups in the folder the close-time backup writes to (the owner's chosen folder, else Backups next to the database).</summary>
public sealed class BackupCatalog(IServiceScopeFactory scopes, PrintSettingsState settings) : IBackupCatalog
{
    public Task<string> FolderAsync()
    {
        var chosen = settings.Current.BackupFolder;
        if (!string.IsNullOrWhiteSpace(chosen)) return Task.FromResult(chosen);
        using var s = scopes.CreateScope();
        var file = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(s.ServiceProvider.GetRequiredService<RewaqDbContext>().Database.GetConnectionString()).DataSource;
        return Task.FromResult(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "Backups"));
    }

    public async Task<IReadOnlyList<BackupEntry>> ListAsync()
    {
        var folder = await FolderAsync();
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateFiles("rewaq-backup-*.db")
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => new BackupEntry(f.FullName, f.Name, f.LastWriteTime, f.Length)).ToList();
    }
}
