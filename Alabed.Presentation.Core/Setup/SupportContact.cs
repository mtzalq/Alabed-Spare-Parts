namespace Alabed.Presentation.Core.Setup;

/// <summary>Who the owner is told to call when something stays broken. One place, so it can become a setting later.</summary>
public static class SupportContact
{
    public const string DefaultName = "اللي ظبّطلك البرنامج";
    public static string Name { get; set; } = DefaultName;
}

/// <summary>First run (DEF-108/109): offer the items import only right after the setup wizard, and only when the shop has no items yet.</summary>
public static class FirstRunImportOffer
{
    public const string Question = "المحل لسه مفيهوش أصناف. عايز تضيف قايمة أصنافك من ملف دلوقتي؟\nهتضيف الأسماء بس، والأسعار تكتبها بعد كده.";

    public static async Task<bool> ShouldOfferAsync(bool wizardJustRan, Import.IItemImportGateway gateway)
    {
        if (!wizardJustRan) return false;
        try { return (await gateway.ExistingNamesAsync()).Count == 0; }
        catch (Exception) { return false; }
    }
}
