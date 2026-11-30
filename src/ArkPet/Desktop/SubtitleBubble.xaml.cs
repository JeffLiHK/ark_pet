using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace ArkPet.Windows.Desktop;

internal partial class SubtitleBubble : UserControl
{
    private static readonly Lazy<Dictionary<string, FontFamily>> InstalledFonts = new(() =>
        Fonts.SystemFontFamilies.GroupBy(font => font.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase));

    public static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
        nameof(Theme), typeof(string), typeof(SubtitleBubble), new PropertyMetadata(PetSettings.ClassicSubtitleTheme));

    public SubtitleBubble()
    {
        InitializeComponent();
        FontFamily = SystemFonts.MessageFontFamily;
        FontSize = PetSettings.DefaultSubtitleSize;
    }

    public string Theme
    {
        get => (string)GetValue(ThemeProperty);
        set => SetValue(ThemeProperty, value);
    }

    internal string Text
    {
        get => SubtitleText.Text;
        set => SubtitleText.Text = value;
    }

    internal static IEnumerable<string> FontNames => InstalledFonts.Value.Keys.Order(StringComparer.CurrentCultureIgnoreCase);

    internal void ApplyAppearance(string theme, string fontName, int size, string language)
    {
        Theme = theme;
        FontFamily = fontName.Length > 0 && InstalledFonts.Value.TryGetValue(fontName, out var font)
            ? font
            : SystemFonts.MessageFontFamily;
        FontSize = size;
        Language = XmlLanguage.GetLanguage(language == PetSettings.Japanese ? "ja-JP" : "zh-TW");
    }
}
