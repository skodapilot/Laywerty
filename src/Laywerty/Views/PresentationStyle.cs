using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Laywerty.ViewModels;
using Laywerty.Core;
using Laywerty.Core.Settings;

namespace Laywerty.Views;

internal static class PresentationStyle
{
    public static TextBlock Text(string? text = null, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (secondary)
            block.Classes.Add("secondary");
        return block;
    }

    public static void ApplyTheme(Window window, ThemePreference preference) =>
        window.RequestedThemeVariant = Theme(preference);

    public static ThemeVariant Theme(ThemePreference preference) =>
        preference switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };

    public static string LayoutLegend(SettingsViewModel model) => model.CurrentLayout switch
    {
        { IsSelectable: true, Language: Language.English } => "EN",
        { IsSelectable: true, Language: Language.Russian } => "RU",
        _ => "—"
    };

    public static T Label<T>(T control, string text) where T : Control
    {
        AutomationProperties.SetName(control, text);
        return control;
    }
}
