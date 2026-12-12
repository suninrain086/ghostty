using Ghostty.Core;
using Ghostty.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ghostty.Features.Settings;

/// Lists problems found while loading the config, with buttons to open
/// the config file or reload it. Mirrors ConfigurationErrorsView in the
/// macOS host. Only one is open at a time; new errors update it.
internal sealed class ConfigErrorsWindow : Window
{
    private static ConfigErrorsWindow? _open;

    private readonly ItemsControl _list = new();
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };

    public static void Show(IReadOnlyList<string> errors)
    {
        if (_open is null)
        {
            _open = new ConfigErrorsWindow();
            _open.Closed += (_, _) => _open = null;
        }
        _open.SetErrors(errors);
        _open.Activate();
    }

    /// Close the window if the config is now clean.
    public static void Dismiss() => _open?.Close();

    private ConfigErrorsWindow()
    {
        Title = "Configuration Errors";
        SystemBackdrop = new MicaBackdrop();
        this.ResizeDips(640, 420);

        var openButton = new Button { Content = "Open Config" };
        openButton.Click += (_, _) => GhosttyApp.OpenConfig();
        var reloadButton = new Button { Content = "Reload Config", Style = AccentStyle() };
        reloadButton.Click += (_, _) => GhosttyApp.Current?.ReloadConfig();
        var ignoreButton = new Button { Content = "Ignore" };
        ignoreButton.Click += (_, _) => Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ignoreButton, openButton, reloadButton },
        };

        var scroller = new ScrollViewer { Content = _list };
        var root = new Grid
        {
            Padding = new Thickness(20),
            RowSpacing = 12,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetRow(_summary, 0);
        Grid.SetRow(scroller, 1);
        Grid.SetRow(buttons, 2);
        root.Children.Add(_summary);
        root.Children.Add(scroller);
        root.Children.Add(buttons);
        Content = root;
    }

    private void SetErrors(IReadOnlyList<string> errors)
    {
        _summary.Text = errors.Count == 1
            ? "1 configuration error was found. Review it below, then reload the config or ignore it."
            : $"{errors.Count} configuration errors were found. Review them below, then reload the config or ignore them.";
        _list.ItemsSource = errors.Select(e => new TextBlock
        {
            Text = e,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Margin = new Thickness(0, 0, 0, 6),
        }).ToList();
    }

    private static Style? AccentStyle() =>
        Application.Current.Resources.TryGetValue("AccentButtonStyle", out var s) ? s as Style : null;
}
