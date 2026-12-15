using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Ghostty.Features.CommandPalette;

/// One palette row.
internal sealed class CommandOption
{
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Subtitle { get; init; }
    public string? Shortcut { get; init; }
    public Windows.UI.Color? Color { get; init; }
    public required Action Run { get; init; }
}

/// The command palette overlay, as the macOS host's CommandPaletteView:
/// a query box over a filtered list. Up/Down move, Enter runs, Escape or
/// a click outside closes.
internal sealed class CommandPalette : Grid
{
    private readonly TextBox _query;
    private readonly ListView _list;
    private IReadOnlyList<CommandOption> _all = [];
    private List<CommandOption> _shown = [];

    /// Raised when the palette closes (ran a command or was dismissed).
    public event Action? Closed;

    public CommandPalette()
    {
        // Dimmed backdrop over the whole window; clicking it closes.
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0, 0, 0));
        Visibility = Visibility.Collapsed;
        Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this)) Close();
        };

        _query = new TextBox
        {
            PlaceholderText = "Execute a command…",
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 10, 12, 10),
            FontSize = 15,
        };
        _query.TextChanged += (_, _) => Filter();
        _query.PreviewKeyDown += OnKey;

        _list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            MaxHeight = 400,
        };
        _list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: CommandOption o }) Run(o);
        };

        var panel = new Border
        {
            Width = 520,
            Margin = new Thickness(0, 60, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"],
            Child = new StackPanel
            {
                Children =
                {
                    _query,
                    new Border { Height = 1, Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"] },
                    _list,
                },
            },
        };
        Children.Add(panel);
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(IReadOnlyList<CommandOption> options)
    {
        _all = options;
        _query.Text = "";
        Filter();
        Visibility = Visibility.Visible;
        _query.Focus(FocusState.Programmatic);
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        Closed?.Invoke();
    }

    private void Run(CommandOption option)
    {
        Close();
        // After the palette is gone and focus is back on the terminal.
        DispatcherQueue.TryEnqueue(() => option.Run());
    }

    /// Case-insensitive match on all words of the query, against the
    /// title, description and subtitle.
    private void Filter()
    {
        var words = _query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _shown = _all.Where(o => words.All(w =>
            o.Title.Contains(w, StringComparison.OrdinalIgnoreCase) ||
            (o.Description?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (o.Subtitle?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
        _list.Items.Clear();
        foreach (var o in _shown) _list.Items.Add(Row(o));
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private static FrameworkElement Row(CommandOption o)
    {
        var title = new TextBlock { Text = o.Title, TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { Children = { title } };
        var sub = o.Subtitle ?? o.Description;
        if (!string.IsNullOrEmpty(sub))
            text.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11,
                Opacity = 0.6,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

        var grid = new Grid
        {
            Tag = o,
            Padding = new Thickness(0, 2, 0, 2),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        if (o.Color is { } c)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(c),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            grid.Children.Add(dot);
        }
        SetColumn(text, 1);
        grid.Children.Add(text);
        if (!string.IsNullOrEmpty(o.Shortcut))
        {
            var key = new TextBlock
            {
                Text = o.Shortcut,
                FontSize = 11,
                Opacity = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            SetColumn(key, 2);
            grid.Children.Add(key);
        }
        return grid;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        int n = _list.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Down when n > 0:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % n;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Up when n > 0:
                _list.SelectedIndex = (_list.SelectedIndex - 1 + n) % n;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                if (_list.SelectedItem is FrameworkElement { Tag: CommandOption o }) Run(o);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                Close();
                e.Handled = true;
                break;
        }
    }
}
