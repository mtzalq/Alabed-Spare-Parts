namespace Alabed.Presentation.Core.Settings;

/// <summary>
/// One-time name upgrade (Dec 2026): the app used to be called «العابد», and a database created back then still
/// carries that as its shop name, so every printed invoice kept the old header. On startup, a stored name that is
/// still exactly the old default becomes the new name once. Any other value was typed by the owner, so it is left
/// alone. The outcome is returned as a line for the startup log.
/// </summary>
public static class ShopNameUpgrade
{
    public const string LegacyDefault = "العابد";

    public static async Task<string> RunAsync(PrintSettingsState state, CancellationToken ct = default)
    {
        var current = state.Current;
        if (!string.Equals(current.ShopName, LegacyDefault, StringComparison.Ordinal))
            return "shop name: left as it is (set by the owner)";

        await state.UpdateAsync(current with { ShopName = PrintSettings.Default.ShopName });
        return $"shop name: was the old default, changed once to {PrintSettings.Default.ShopName}";
    }
}
