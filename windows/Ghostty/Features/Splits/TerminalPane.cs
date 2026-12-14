using Ghostty.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ghostty.Features.Splits;

/// One terminal in a split tree: the surface plus what is drawn over it
/// (process-exited bar, link URL, and the dim shown while unfocused).
/// The leaf type of a tab's SplitTree.
internal sealed class TerminalPane : Grid
{
    public TerminalSurface Surface { get; }

    /// Set by prompt_surface_title; shown instead of the program's title.
    public string? TitleOverride { get; set; }

    /// The title to show for this pane.
    public string Title => TitleOverride ?? Surface.Title;

    private readonly InfoBar _exitBar;
    private readonly Border _linkBanner;
    private readonly TextBlock _linkText;
    private readonly Border _dim;

    public TerminalPane(TerminalSurface.Options? options = null)
    {
        Surface = new TerminalSurface(options);
        Surface.LinkHovered += OnLinkHovered;
        Surface.ChildExited += OnChildExited;

        // Shown when the process exits but the surface stays open, as the
        // macOS host's ChildExitedMessageBar does.
        _exitBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8),
        };

        // Link URL shown at the bottom left while hovering a link.
        _linkText = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Colors.White),
        };
        _linkBanner = new Border
        {
            Child = _linkText,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE0, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(0, 4, 0, 0),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            MaxWidth = 700,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        // unfocused-split-opacity: a translucent fill over panes that are
        // not focused, only when the tab has splits.
        _dim = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed };

        Children.Add(Surface);
        Children.Add(_dim);
        Children.Add(_exitBar);
        Children.Add(_linkBanner);
    }

    /// Dim the pane (or not). opacity is unfocused-split-opacity: 1 means
    /// no dimming.
    public void SetDimmed(bool dimmed, double opacity, Windows.UI.Color fill)
    {
        if (!dimmed || opacity >= 1)
        {
            _dim.Visibility = Visibility.Collapsed;
            return;
        }
        _dim.Background = new SolidColorBrush(fill) { Opacity = 1 - opacity };
        _dim.Visibility = Visibility.Visible;
    }

    private void OnChildExited(Native.ChildExited info)
    {
        var threshold = GhosttyApp.Current?.Config.AbnormalExitRuntime ?? TimeSpan.FromMilliseconds(250);
        bool abnormal = info.ExitCode != 0 || TimeSpan.FromMilliseconds(info.RuntimeMs) <= threshold;

        _exitBar.Severity = abnormal ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        _exitBar.Title = info.ExitCode == 0 ? "Process exited" : $"Process exited with code {info.ExitCode}";
        _exitBar.Message = TimeSpan.FromMilliseconds(info.RuntimeMs) <= threshold
            ? $"after {FormatRuntime(info.RuntimeMs)}. Press any key to close the terminal."
            : "Press any key to close the terminal.";
        _exitBar.IsOpen = true;
    }

    private static string FormatRuntime(ulong ms) =>
        ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.#} s";

    private void OnLinkHovered(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            _linkBanner.Visibility = Visibility.Collapsed;
            return;
        }
        _linkText.Text = url;
        _linkBanner.Visibility = Visibility.Visible;
    }
}
