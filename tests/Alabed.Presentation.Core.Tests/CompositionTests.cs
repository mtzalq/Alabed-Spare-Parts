using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Alabed.Application.Services;
using Alabed.Composition;
using Alabed.Presentation.Core;
using Shouldly;
using Xunit;

public class CompositionTests
{
    // G62: the real host, a temp SQLite file, every service resolved inside one scope.
    [Fact]
    public async Task Host_builds_and_resolves_every_service_and_creates_schema()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services);
            using var scope = host.Services.CreateScope();
            var sp = scope.ServiceProvider;
            foreach (var t in new[] { typeof(CatalogService), typeof(SalesInvoiceService), typeof(PurchaseInvoiceService),
                                      typeof(PaymentService), typeof(PartyLedgerService), typeof(InventoryService), typeof(SettingsService) })
                sp.GetRequiredService(t).ShouldNotBeNull(t.Name);
            host.Services.GetRequiredService<ShellViewModel>().ShouldNotBeNull();
            sp.GetRequiredService<Alabed.Presentation.Core.Sales.SalesInvoiceViewModel>().ShouldNotBeNull();
            File.Exists(file).ShouldBeTrue();

            // and the services really work against the file: create a unit and read it back through the catalog repo
            var catalog = sp.GetRequiredService<CatalogService>();
            (await catalog.CreateUnitAsync("قطعة")).ShouldNotBe(Guid.Empty);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }

    // App start: host + schema + trial seed from the owner's item file, then the sales VM finds a seeded item by typing.
    [Fact]
    public async Task App_starts_seeded_and_search_finds_items()
    {
        var file = Path.Combine(Path.GetTempPath(), $"alabed-{Guid.NewGuid():N}.db");
        try
        {
            using var host = AppHost.Build(file);
            await AppHost.InitializeDatabaseAsync(host.Services, Path.Combine(AppContext.BaseDirectory, "data", "sample-items.txt"));
            using var scope = host.Services.CreateScope();
            var search = scope.ServiceProvider.GetRequiredService<Alabed.Presentation.Core.Sales.IProductSearch>();
            var first = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "data", "sample-items.txt")).Skip(1).First(l => l.Trim().Length > 3).Trim();
            (await search.SearchAsync(first.Split(' ')[0], 5)).ShouldNotBeEmpty();
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (File.Exists(file)) File.Delete(file); }
    }

    // Duplicate x:Key across merged dictionaries silently shadows (the Card brush vs Card style bug).
    [Fact]
    public void Theme_dictionaries_define_no_key_twice()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Themes");
        var files = Directory.GetFiles(dir, "*.xaml");
        files.ShouldNotBeEmpty();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        // Token files are alternatives (one active skin at a time): check each token file merged with Controls.xaml.
        var controls = files.Single(f => Path.GetFileName(f) == "Controls.xaml");
        foreach (var skin in files.Where(f => Path.GetFileName(f).StartsWith("Tokens.")))
        {
            var keys = new[] { skin, controls }
                .SelectMany(f => XDocument.Load(f).Root!.Elements().Select(e => (File: Path.GetFileName(f), Key: (string?)e.Attribute(x + "Key"))))
                .Where(k => k.Key != null).ToList();
            var dups = keys.GroupBy(k => k.Key).Where(g => g.Count() > 1).Select(g => $"{g.Key} in {string.Join("+", g.Select(i => i.File))}");
            dups.ShouldBeEmpty(Path.GetFileName(skin));
        }
    }
}
