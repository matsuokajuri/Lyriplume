using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using AppleMusicDesktopLyrics.Core.Localization;
using AppleMusicDesktopLyrics.Core.Models;
using Binding = System.Windows.Data.Binding;
using FontFamily = System.Windows.Media.FontFamily;

namespace AppleMusicDesktopLyrics.App;

/// <summary>The language of the windows: their texts, and fonts with the right
/// character shapes for it.</summary>
internal static class InterfaceLanguage
{
    /// <summary>Applies a language setting. Open windows change at once.</summary>
    public static void Apply(string setting)
    {
        UiText.Current.Use(setting);
        var language = UiText.Current.Language;

        // WPF has texts of its own, such as the menu of a text box.
        var culture = UiText.NormalizeSetting(setting) == UiText.FollowWindows
            ? UiText.WindowsCulture
            : CultureInfo.GetCultureInfo(language);
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        var font = language switch
        {
            "zh-Hant" => "Microsoft JhengHei UI, Microsoft YaHei UI",
            "ja" => "Yu Gothic UI, Microsoft YaHei UI",
            "ko" => "Malgun Gothic, Microsoft YaHei UI",
            _ => "Microsoft YaHei UI"
        };
        var resources = System.Windows.Application.Current.Resources;
        resources["AppleFontFamily"] = new FontFamily("Segoe UI Variable Text, Segoe UI, " + font);
        resources["AppleTitleFontFamily"] = new FontFamily("Segoe UI Variable Display, Segoe UI, " + font);
        // The Chinese fonts have nothing between regular and bold, which is too heavy
        // for small headings.
        resources["AppleHeaderWeight"] = language.StartsWith("zh") ? FontWeights.Normal : FontWeights.SemiBold;
        resources["AppleLanguage"] = XmlLanguage.GetLanguage(language);
    }

    /// <summary>The language as that of a line of lyrics, for messages shown in their
    /// place.</summary>
    public static LyricsLanguage OfMessages => UiText.Current.Language switch
    {
        "zh-Hans" => LyricsLanguage.ChineseSimplified,
        "zh-Hant" => LyricsLanguage.ChineseTraditional,
        "ja" => LyricsLanguage.Japanese,
        "ko" => LyricsLanguage.Korean,
        _ => LyricsLanguage.English
    };

    /// <summary>Shows a message that follows the language from then on.</summary>
    public static void SetMessage(this FrameworkElement element, DependencyProperty property, UiMessage message) =>
        element.SetBinding(property, CreateBinding(message));

    public static void SetMessage(
        this FrameworkElement element, DependencyProperty property, string key, params object[] arguments) =>
        element.SetMessage(property, new UiMessage(key, arguments));

    internal static Binding CreateBinding(UiMessage message) => new(nameof(UiText.Language))
    {
        Source = UiText.Current,
        Mode = BindingMode.OneWay,
        Converter = new MessageConverter(message)
    };

    private sealed class MessageConverter(UiMessage message) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            message.ToString();

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}

/// <summary>A text of the interface in XAML: <c>{local:Text common.close}</c>.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TextExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")]
    public string Key { get; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        InterfaceLanguage.CreateBinding(new UiMessage(Key)).ProvideValue(serviceProvider);
}
