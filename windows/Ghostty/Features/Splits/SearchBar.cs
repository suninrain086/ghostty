using Ghostty.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Ghostty.Features.Splits;

/// The find bar shown over a pane, as the macOS host's
/// SurfaceSearchOverlay: a text box, the match count, next/previous and
/// close buttons. The needle is sent to libghostty with the search:
/// binding action (debounced for short needles, as macOS does); the core
/// reports totals and the selected match back through actions.
internal sealed class SearchBar : Grid
{
    private readonly TerminalSurface _surface;
    private readonly TextBox _box;
    private readonly TextBlock _count;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private string _sent = "";
    private long? _total;
    private long? _selected;

    /// Raised when the bar should close (Escape on an empty needle, or the
    /// close button). The owner hides it and ends the search.
    public event Action? CloseRequested;

    public SearchBar(TerminalSurface surface)
    {
        _surface = surface;
        _box = new TextBox
        {
            PlaceholderText = "Search",
            Width = 200,
            Padding = new Thickness(8, 4, 56, 4),
            MinHeight = 0,
        };
        _count = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 8, 0),
            IsHitTestVisible = false,
        };
        var field = new Grid { Children = { _box, _count } };

        Button Btn(string glyph, string tip, Action onClick)
        {
            var b = new Button
            {
                Content = new FontIcon { Glyph = glyph, FontSize = 12 },
                Padding = new Thickness(6, 4, 6, 4),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
            };
            ToolTipService.SetToolTip(b, tip);
            b.Click += (_, _) => onClick();
            return b;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children =
            {
                field,
                // Segoe Fluent Icons: ChevronUp, ChevronDown, Cancel.
                Btn("\uE70E", "Next match (Enter)", () => Navigate(next: true)),
                Btn("\uE70D", "Previous match (Shift+Enter)", () => Navigate(next: false)),
                Btn("\uE711", "Close (Escape)", () => CloseRequested?.Invoke()),
            },
        };
        // Border is sealed, so the bar is a Grid holding the styled border.
        Children.Add(new Border
        {
            Child = row,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
        });
        Margin = new Thickness(8);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Visibility = Visibility.Collapsed;

        _box.TextChanged += (_, _) => OnNeedleChanged();
        _box.KeyDown += OnKeyDown;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Send(_box.Text);
        };
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// start_search: show the bar with needle (or keep the current text
    /// when needle is empty) and focus it.
    public void Open(string? needle)
    {
        Visibility = Visibility.Visible;
        if (!string.IsNullOrEmpty(needle) && needle != _box.Text) _box.Text = needle;
        _box.Focus(FocusState.Programmatic);
        _box.SelectAll();
        // Re-run the search in case the bar was opened with old text.
        if (!string.IsNullOrEmpty(_box.Text)) Send(_box.Text, force: true);
        UpdateCount();
    }

    /// end_search (from the core or from closing): hide and reset counts.
    public void Hide()
    {
        _debounce.Stop();
        Visibility = Visibility.Collapsed;
        _total = _selected = null;
        _sent = "";
        UpdateCount();
    }

    public void SetTotal(long total)
    {
        _total = total >= 0 ? total : null;
        UpdateCount();
    }

    public void SetSelected(long selected)
    {
        _selected = selected >= 0 ? selected : null;
        UpdateCount();
    }

    private void UpdateCount()
    {
        _count.Text = (_selected, _total) switch
        {
            ({ } s, { } t) => $"{s + 1}/{t}",
            ({ } s, null) => $"{s + 1}/?",
            (null, { } t) => $"-/{t}",
            _ => "",
        };
    }

    private void OnNeedleChanged()
    {
        // Short needles match a lot; wait a moment before searching them.
        _debounce.Stop();
        var text = _box.Text;
        if (text.Length == 0 || text.Length >= 3) Send(text);
        else _debounce.Start();
    }

    private void Send(string needle, bool force = false)
    {
        if (!force && needle == _sent) return;
        _sent = needle;
        _surface.PerformAction("search:" + needle);
    }

    private void Navigate(bool next)
    {
        Send(_box.Text);
        _surface.PerformAction(next ? "navigate_search:next" : "navigate_search:previous");
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                bool shift = Helpers.Win32.IsDown(Helpers.Win32.VK_SHIFT);
                Navigate(next: !shift);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                // As macOS: Escape closes an empty bar, otherwise it
                // returns focus to the terminal and keeps the search.
                if (_box.Text.Length == 0) CloseRequested?.Invoke();
                else _surface.Focus(FocusState.Programmatic);
                e.Handled = true;
                break;
        }
    }
}
