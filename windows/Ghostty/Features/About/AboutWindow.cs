using Ghostty.Core;
using Ghostty.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ghostty.Features.About;

/// The About window, as the macOS host's AboutView: name, tagline,
/// version (linking to release notes for releases, to the commit for tip
/// builds), build mode, and links to the docs and GitHub. One at a time.
internal sealed class AboutWindow : Window
{
    private static AboutWindow? _open;

    private const string GitHub = "https://github.com/ghostty-org/ghostty";
    private const string Docs = "https://ghostty.org/docs";

    public static void Show()
    {
        if (_open is not null)
        {
            _open.Activate();
            return;
        }
        _open = new AboutWindow();
        _open.Closed += (_, _) => _open = null;
        _open.Activate();
    }

    private AboutWindow()
    {
        Title = "About Ghostty";
        SystemBackdrop = new MicaBackdrop();
        this.ResizeDips(420, 380);
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p)
        {
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
        }
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Ghostty.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        var (version, mode) = Info();
        var panel = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(32),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var png = Path.Combine(AppContext.BaseDirectory, "Assets", "Ghostty.png");
        if (File.Exists(png))
            panel.Children.Add(new Image
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(png)),
                Width = 96,
                Height = 96,
            });
        panel.Children.Add(new TextBlock
        {
            Text = "Ghostty",
            FontSize = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Fast, native, feature-rich terminal\nemulator pushing modern features.",
            TextAlignment = TextAlignment.Center,
            Opacity = 0.7,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });

        var rows = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        void Row(string label, string text, string? url)
        {
            int r = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetRow(l, r);
            rows.Children.Add(l);
            FrameworkElement v = url is null
                ? new TextBlock { Text = text, IsTextSelectionEnabled = true }
                : new HyperlinkButton { Content = text, NavigateUri = new Uri(url), Padding = new Thickness(0) };
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            rows.Children.Add(v);
        }
        if (!string.IsNullOrEmpty(version)) Row("Version", version, VersionUrl(version));
        Row("Build", mode, null);
        panel.Children.Add(rows);

        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                new HyperlinkButton { Content = "Docs", NavigateUri = new Uri(Docs) },
                new HyperlinkButton { Content = "GitHub", NavigateUri = new Uri(GitHub) },
            },
        });
        Content = new Grid { Children = { panel } };
    }

    private static unsafe (string Version, string Mode) Info()
    {
        var info = Native.ghostty_info();
        string version = info.Version == null ? "" : System.Text.Encoding.UTF8.GetString(info.Version, checked((int)info.VersionLen));
        string mode = info.BuildMode switch
        {
            0 => "Debug",
            1 => "ReleaseSafe",
            2 => "ReleaseFast",
            3 => "ReleaseSmall",
            _ => "Unknown",
        };
        return (version, mode);
    }

    /// Release notes for x.y.z, the commit for a tip build (x.y.z-dev+hash
    /// or a bare hash), nothing otherwise.
    private static string? VersionUrl(string version)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+$"))
            return $"https://ghostty.org/docs/install/release-notes/{version.Replace('.', '-')}";
        var m = System.Text.RegularExpressions.Regex.Match(version, @"(?:\+|^)([0-9a-f]{7,40})$");
        return m.Success ? $"{GitHub}/commits/{m.Groups[1].Value}" : null;
    }
}
