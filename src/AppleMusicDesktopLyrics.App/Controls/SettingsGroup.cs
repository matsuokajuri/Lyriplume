using System.Windows;
using System.Windows.Controls;

namespace AppleMusicDesktopLyrics.App.Controls;

/// <summary>Rows that belong together, in one rounded box, with a heading above and
/// an explanation below.</summary>
public sealed class SettingsGroup : ItemsControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(SettingsGroup));

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(string), typeof(SettingsGroup));

    public string? Header
    {
        get => (string?)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string? Footer
    {
        get => (string?)GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }
}

/// <summary>A row of a <see cref="SettingsGroup"/>: what it is on the left, the
/// control for it on the right.</summary>
public sealed class SettingRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(SettingRow));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(SettingRow));

    public static readonly DependencyProperty NeedsAttentionProperty = DependencyProperty.Register(
        nameof(NeedsAttention), typeof(bool), typeof(SettingRow));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Hint
    {
        get => (string?)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>The hint says that something is wrong.</summary>
    public bool NeedsAttention
    {
        get => (bool)GetValue(NeedsAttentionProperty);
        set => SetValue(NeedsAttentionProperty, value);
    }

    // So that a screen reader and a click on the text reach the control.
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is FrameworkElement element
            && System.Windows.Automation.AutomationProperties.GetName(element).Length == 0)
        {
            element.SetBinding(
                System.Windows.Automation.AutomationProperties.NameProperty,
                new System.Windows.Data.Binding(nameof(Title)) { Source = this });
        }
    }
}
