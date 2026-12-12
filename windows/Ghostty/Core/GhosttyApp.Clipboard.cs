using Ghostty.Helpers;
using Windows.ApplicationModel.DataTransfer;

namespace Ghostty.Core;

// Kept out of the unsafe part of GhosttyApp: C# does not allow await in an
// unsafe context.
internal sealed partial class GhosttyApp
{
    private static async Task ReadClipboardAsync(TerminalSurface surface, nint state)
    {
        string text = "";
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text))
                text = await content.GetTextAsync();
        }
        catch (Exception e)
        {
            Log.Info($"clipboard read failed: {e.Message}");
        }
        surface.CompleteClipboardRead(state, text);
    }
}
