using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Laywerty.ViewModels;
using Laywerty.Core;
using Laywerty.Core.Settings;

namespace Laywerty.Views;

internal readonly record struct ContrastPalette(Color Window, Color WindowText, Color Control, Color ControlText,
    Color Highlight, Color HighlightText, Color GrayText);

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

    public static void ApplyContrast(Window window)
    {
        bool highContrast = Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        static Color Convert(System.Drawing.Color color) => Color.FromArgb(color.A, color.R, color.G, color.B);
        ApplyContrast(window, highContrast ? new ContrastPalette(
            Convert(System.Drawing.SystemColors.Window), Convert(System.Drawing.SystemColors.WindowText),
            Convert(System.Drawing.SystemColors.Control), Convert(System.Drawing.SystemColors.ControlText),
            Convert(System.Drawing.SystemColors.Highlight), Convert(System.Drawing.SystemColors.HighlightText),
            Convert(System.Drawing.SystemColors.GrayText)) : null);
    }

    internal static void ApplyContrast(Window window, ContrastPalette? palette)
    {
        window.Classes.Set("highContrast", palette.HasValue);
        var dictionaries = window.Resources.MergedDictionaries;
        foreach (var previous in dictionaries.OfType<ContrastResources>().ToArray())
            dictionaries.Remove(previous);
        if (palette is { } colors)
            dictionaries.Add(new ContrastResources(colors));
    }

    // Fluent 12 содержит отдельные кисти контролов, созданные через StaticResource.
    // Подменяем их конечные ключи, чтобы смена палитры работала и для уже созданных шаблонов.
    private sealed class ContrastResources : ResourceDictionary
    {
        public ContrastResources(ContrastPalette palette)
        {
            Set(palette.Window, "SystemRegionBrush", "SystemControlPageBackgroundChromeLowBrush",
                "SystemControlBackgroundAltHighBrush", "SystemControlBackgroundChromeMediumLowBrush",
                "SettingsCardBackgroundBrush", "SettingsFocusInnerBrush",
                "HyperlinkButtonBackground", "HyperlinkButtonBackgroundDisabled",
                "ComboBoxDropDownBackground", "ComboBoxItemBackground", "TextControlBackground",
                "TextControlBackgroundFocused", "TextControlBackgroundPointerOver", "TextControlBackgroundDisabled",
                "ScrollBarBackground", "ScrollBarBackgroundPointerOver", "ScrollBarTrackFill",
                "ScrollBarTrackFillPointerOver", "ScrollViewerScrollBarsSeparatorBackground",
                "MenuFlyoutPresenterBackground", "MenuFlyoutItemBackground", "MenuFlyoutItemBackgroundDisabled");
            Set(palette.WindowText, "SystemControlForegroundBaseHighBrush", "SystemControlForegroundBaseMediumHighBrush",
                "SystemControlForegroundBaseLowBrush", "SystemControlErrorTextForegroundBrush", "SettingsCardBorderBrush",
                "SettingSecondaryBrush", "StatusWarningBrush", "OverviewActiveBrush", "SettingsFocusBrush",
                "HyperlinkButtonForeground", "HyperlinkButtonForegroundVisited", "HyperlinkButtonBorderBrush",
                "ComboBoxDropDownBorderBrush", "ComboBoxBackgroundBorderBrushFocused", "ComboBoxBackgroundBorderBrushUnfocused",
                "ComboBoxItemForeground", "TextControlForeground", "TextControlForegroundFocused",
                "TextControlForegroundPointerOver", "TextControlPlaceholderForeground", "TextControlBorderBrush",
                "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver", "SettingControlBorderBrush",
                "ScrollBarForeground", "ScrollBarBorderBrush", "ScrollBarTrackStroke", "ScrollBarTrackStrokePointerOver",
                "ScrollBarPanningThumbBackground", "SystemControlFocusVisualPrimaryBrush",
                "MenuFlyoutPresenterBorderBrush", "MenuFlyoutItemForeground", "MenuFlyoutItemKeyboardAcceleratorTextForeground",
                "MenuFlyoutSubItemChevron");
            Set(palette.Control, "ButtonBackground", "ComboBoxBackground", "ComboBoxBackgroundUnfocused",
                "ToggleSwitchContainerBackground", "ToggleSwitchContainerBackgroundPointerOver",
                "ToggleSwitchContainerBackgroundPressed", "ToggleSwitchFillOff", "ToggleSwitchFillOffPointerOver",
                "ToggleSwitchFillOffPressed", "ToggleSwitchFillOffDisabled", "ScrollBarButtonBackground",
                "ScrollBarButtonBackgroundDisabled", "TextControlButtonBackground");
            Set(palette.ControlText, "ButtonForeground", "ButtonBorderBrush", "ComboBoxForeground",
                "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed", "ComboBoxBorderBrush",
                "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownGlyphForegroundFocused",
                "ComboBoxDropDownGlyphForegroundFocusedPressed", "ComboBoxPlaceHolderForeground",
                "ComboBoxPlaceHolderForegroundFocusedPressed", "ToggleSwitchContentForeground",
                "ToggleSwitchKnobFillOff", "ToggleSwitchKnobFillOffPointerOver", "ToggleSwitchKnobFillOffPressed",
                "ToggleSwitchStrokeOff", "ToggleSwitchStrokeOffPointerOver", "ToggleSwitchStrokeOffPressed",
                "ScrollBarButtonBorderBrush", "ScrollBarButtonArrowForeground", "TextControlButtonForeground", "TextControlButtonBorderBrush");
            Set(palette.Highlight, "SystemControlHighlightAccentBrush", "SystemControlHighlightListLowBrush",
                "SystemControlHighlightListMediumBrush", "SystemControlHighlightListAccentLowBrush",
                "SystemControlHighlightListAccentMediumBrush", "SystemControlHighlightListAccentHighBrush",
                "TextControlSelectionHighlightColor", "ToggleSwitchFillOn", "ToggleSwitchFillOnPointerOver",
                "ToggleSwitchFillOnPressed", "ToggleSwitchStrokeOn", "ToggleSwitchStrokeOnPointerOver",
                "ToggleSwitchStrokeOnPressed", "AccentButtonBackground", "AccentButtonBorderBrush",
                "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed");
            Set(palette.HighlightText, "SystemControlHighlightAltBaseHighBrush", "ContrastSelectedTextBrush",
                "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed",
                "AccentButtonForeground");
            Set(palette.GrayText, "SystemControlDisabledBaseMediumLowBrush", "DisabledCardBorderBrush",
                "ButtonForegroundDisabled", "ButtonBorderBrushDisabled", "AccentButtonForegroundDisabled",
                "HyperlinkButtonForegroundDisabled", "HyperlinkButtonBorderBrushDisabled",
                "AccentButtonBorderBrushDisabled", "ComboBoxForegroundDisabled", "ComboBoxBorderBrushDisabled",
                "ComboBoxDropDownGlyphForegroundDisabled", "TextControlForegroundDisabled", "TextControlBorderBrushDisabled",
                "ToggleSwitchHeaderForegroundDisabled", "ToggleSwitchKnobFillOffDisabled",
                "ToggleSwitchStrokeOffDisabled", "ToggleSwitchStrokeOnDisabled", "ToggleSwitchFillOnDisabled",
                "ScrollBarButtonArrowForegroundDisabled", "ScrollBarButtonBorderBrushDisabled", "ScrollBarThumbFillDisabled",
                "MenuFlyoutItemForegroundDisabled", "MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled",
                "MenuFlyoutSubItemChevronDisabled");
            Set(palette.Control, "ButtonBackgroundDisabled", "AccentButtonBackgroundDisabled", "ComboBoxBackgroundDisabled",
                "ToggleSwitchKnobFillOnDisabled");
            Set(palette.Window, "SystemControlFocusVisualSecondaryBrush", "SystemControlBackgroundBaseLowBrush",
                "ComboBoxItemBackgroundDisabled", "ComboBoxItemBackgroundSelectedDisabled");
            Set(palette.GrayText, "ComboBoxItemForegroundDisabled", "ComboBoxItemForegroundSelectedDisabled",
                "ComboBoxItemBorderBrushDisabled", "ComboBoxItemBorderBrushSelectedDisabled");
            foreach (string state in new[] { "PointerOver", "Pressed" })
            {
                foreach (string prefix in new[] { "Button", "AccentButton", "ComboBoxItem", "TextControlButton", "HyperlinkButton" })
                {
                    Set(palette.Highlight, $"{prefix}Background{state}", $"{prefix}BorderBrush{state}");
                    Set(palette.HighlightText, $"{prefix}Foreground{state}");
                }
                Set(palette.HighlightText, $"HyperlinkButtonForegroundVisited{state}");
                Set(palette.Highlight, $"ScrollBarButtonBackground{state}", $"ScrollBarButtonBorderBrush{state}");
                Set(palette.HighlightText, $"ScrollBarButtonArrowForeground{state}");
                Set(palette.Highlight, $"MenuFlyoutItemBackground{state}");
                Set(palette.HighlightText, $"MenuFlyoutItemForeground{state}",
                    $"MenuFlyoutItemKeyboardAcceleratorTextForeground{state}", $"MenuFlyoutSubItemChevron{state}");
                Set(palette.Control, $"ComboBoxBackground{state}");
                Set(palette.ControlText, $"ComboBoxBorderBrush{state}");
            }
            foreach (string state in new[] { "Selected", "SelectedPointerOver", "SelectedPressed" })
            {
                Set(palette.Highlight, $"ComboBoxItemBackground{state}", $"ComboBoxItemBorderBrush{state}");
                Set(palette.HighlightText, $"ComboBoxItemForeground{state}");
            }
            Set(palette.HighlightText, "MenuFlyoutSubItemChevronSubMenuOpened");
            this["ScrollBarThumbBackgroundColor"] = palette.WindowText;
            this["SystemAccentColor"] = palette.Highlight;
        }

        private void Set(Color color, params string[] keys)
        {
            var brush = new SolidColorBrush(color);
            foreach (string key in keys)
                this[key] = brush;
        }
    }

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

// Карточка сохраняет порядок элементов и при узком содержимом переносит управление под текст.
public sealed class SettingRow : Grid
{
    private const double CompactContentWidth = 420;
    private const double PreferredTextWidth = 240;
    private const double ColumnGap = 16;
    private bool? compact;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2)
            return base.MeasureOverride(availableSize);

        var first = Children[0];
        var second = Children[1];
        first.Measure(Size.Infinity);
        second.Measure(Size.Infinity);
        double requiredWidth = Math.Min(first.DesiredSize.Width, PreferredTextWidth) + ColumnGap + second.DesiredSize.Width;
        bool narrow = second.IsVisible && availableSize.Width < Math.Max(CompactContentWidth, requiredWidth);
        if (compact != narrow)
        {
            compact = narrow;
            ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,Auto");
            RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
            ColumnSpacing = ColumnGap;
            RowSpacing = 8;
            SetColumn(second, narrow ? 0 : 1);
            SetRow(second, narrow ? 1 : 0);
        }
        return base.MeasureOverride(availableSize);
    }
}

// Заголовок и нижняя строка сохраняют собственную прокрутку при крупном тексте.
public sealed class BoundedSettingsScroll : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);
    public static readonly StyledProperty<double> RegionHeightProperty =
        AvaloniaProperty.Register<BoundedSettingsScroll, double>(nameof(RegionHeight));

    static BoundedSettingsScroll() => AffectsMeasure<BoundedSettingsScroll>(RegionHeightProperty);

    public double RegionHeight
    {
        get => GetValue(RegionHeightProperty);
        set => SetValue(RegionHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double limit = RegionHeight > 0 ? RegionHeight / 3 : availableSize.Height;
        return base.MeasureOverride(new Size(availableSize.Width, Math.Min(availableSize.Height, limit)));
    }
}

// Список занимает остаток высоты; если текст вырос, прокручивается также вся страница.
public sealed class ListPageLayout : Grid
{
    private const double MinimumListHeight = 112;
    public static readonly StyledProperty<double> ViewportHeightProperty =
        AvaloniaProperty.Register<ListPageLayout, double>(nameof(ViewportHeight));

    static ListPageLayout() => AffectsMeasure<ListPageLayout>(ViewportHeightProperty);

    public double ViewportHeight
    {
        get => GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double minimumHeight = RowSpacing * (RowDefinitions.Count - 1);
        foreach (var child in Children)
        {
            if (RowDefinitions[GetRow(child)].Height.IsStar)
            {
                minimumHeight += Math.Max(MinimumListHeight, child.MinHeight);
                continue;
            }
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            minimumHeight += child.DesiredSize.Height;
        }

        double height = Math.Max(minimumHeight, ViewportHeight - Margin.Top - Margin.Bottom);
        var measured = base.MeasureOverride(new Size(availableSize.Width, height));
        return new Size(measured.Width, Math.Max(height, measured.Height));
    }
}
