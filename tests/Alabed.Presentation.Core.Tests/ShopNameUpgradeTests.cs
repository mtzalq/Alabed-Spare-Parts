using Alabed.Presentation.Core.Settings;
using Shouldly;
using Xunit;

namespace Alabed.Presentation.Core.Tests;

/// <summary>
/// Dec 2026 rename: a database still holding the old default shop name gets the new one once on startup; a name the
/// owner typed himself is never touched. Both outcomes return a line for the startup log.
/// </summary>
public class ShopNameUpgradeTests
{
    private sealed class Store(PrintSettings initial) : IPrintSettingsStore
    {
        public PrintSettings Saved { get; private set; } = initial;
        public int Saves { get; private set; }
        public Task<PrintSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Saved);
        public Task SaveAsync(PrintSettings settings, CancellationToken ct = default) { Saved = settings; Saves++; return Task.CompletedTask; }
    }

    private static async Task<(PrintSettingsState State, Store Store, string Log)> RunAsync(PrintSettings start)
    {
        var store = new Store(start);
        var state = new PrintSettingsState(store);
        await state.LoadAsync();
        var log = await ShopNameUpgrade.RunAsync(state);
        return (state, store, log);
    }

    [Fact]
    public async Task The_old_default_is_replaced_once_and_saved()
    {
        var (state, store, log) = await RunAsync(PrintSettings.Default with { ShopName = ShopNameUpgrade.LegacyDefault });
        state.Current.ShopName.ShouldBe("العابد لقطع الغيار");
        store.Saves.ShouldBe(1);
        store.Saved.ShopName.ShouldBe("العابد لقطع الغيار");
        log.ShouldContain("changed once");

        // Running again on the upgraded database changes nothing and saves nothing.
        var again = await ShopNameUpgrade.RunAsync(state);
        store.Saves.ShouldBe(1);
        again.ShouldContain("left as it is");
    }

    [Fact]
    public async Task A_name_the_owner_typed_is_never_touched()
    {
        var (state, store, log) = await RunAsync(PrintSettings.Default with { ShopName = "محل غيار ابو احمد" });
        state.Current.ShopName.ShouldBe("محل غيار ابو احمد");
        store.Saves.ShouldBe(0);
        log.ShouldContain("left as it is");
    }
}
