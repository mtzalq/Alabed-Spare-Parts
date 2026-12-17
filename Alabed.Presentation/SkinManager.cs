using System.Windows;
using System.IO;
namespace Alabed;

/// <summary>
/// Live skin swap: replaces merged dictionary 0 (Tokens.{Name}.xaml). Views use DynamicResource, so no restart.
/// Skins: Modern (default), Daftar, Jeans, Zogag, Kohly. Unknown names are ignored.
/// </summary>
public static class SkinManager
{
    public static readonly string[] Names = { "Modern", "Daftar", "Jeans", "Zogag", "Kohly" };
    public static bool Apply(string name)
    {
        if (!Names.Contains(name)) return false;
        var uri = new Uri($"Themes/Tokens.{name}.xaml", UriKind.Relative);
        ResourceDictionary d;
        try { d = new ResourceDictionary { Source = uri }; } catch (IOException) { return false; }
        System.Windows.Application.Current.Resources.MergedDictionaries[0] = d;
        return true;
    }
}
