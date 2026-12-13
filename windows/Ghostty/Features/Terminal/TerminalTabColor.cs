using Windows.UI;

namespace Ghostty.Features.Terminal;

/// Colors a tab can be marked with, as in the macOS host's
/// TerminalTabColor. The values are stored in saved window state, so
/// only append.
internal enum TerminalTabColor
{
    None,
    Blue,
    Purple,
    Pink,
    Red,
    Orange,
    Yellow,
    Green,
    Teal,
    Graphite,
}

internal static class TerminalTabColorExtensions
{
    public static string DisplayName(this TerminalTabColor c) => c.ToString();

    /// The macOS system colors (dark appearance variants).
    public static Color? DisplayColor(this TerminalTabColor c) => c switch
    {
        TerminalTabColor.Blue => Color.FromArgb(0xFF, 0x0A, 0x84, 0xFF),
        TerminalTabColor.Purple => Color.FromArgb(0xFF, 0xBF, 0x5A, 0xF2),
        TerminalTabColor.Pink => Color.FromArgb(0xFF, 0xFF, 0x37, 0x5F),
        TerminalTabColor.Red => Color.FromArgb(0xFF, 0xFF, 0x45, 0x3A),
        TerminalTabColor.Orange => Color.FromArgb(0xFF, 0xFF, 0x9F, 0x0A),
        TerminalTabColor.Yellow => Color.FromArgb(0xFF, 0xFF, 0xD6, 0x0A),
        TerminalTabColor.Green => Color.FromArgb(0xFF, 0x30, 0xD1, 0x58),
        TerminalTabColor.Teal => Color.FromArgb(0xFF, 0x63, 0xE6, 0xE2),
        TerminalTabColor.Graphite => Color.FromArgb(0xFF, 0x98, 0x98, 0x9D),
        _ => null,
    };
}
