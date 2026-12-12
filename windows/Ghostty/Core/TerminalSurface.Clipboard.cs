using Ghostty.Features.ClipboardConfirmation;
using Ghostty.Helpers;
using Microsoft.UI.Xaml;

namespace Ghostty.Core;

// Kept out of the unsafe part of TerminalSurface: C# does not allow await
// in an unsafe context.
internal sealed partial class TerminalSurface
{
    /// Ask the user about an unsafe paste or a program's clipboard access,
    /// then complete or deny the request.
    internal async Task ConfirmClipboardAsync(nint state, Request request)
    {
        if (_surface == 0 || XamlRoot is null)
        {
            DenyClipboardRequest(state);
            return;
        }

        ClipboardConfirmationDialog.Result result;
        try
        {
            result = await ClipboardConfirmationDialog.ShowAsync(XamlRoot, request);
        }
        catch (Exception e)
        {
            // Only one ContentDialog can be open per window; a second
            // request while one is up is denied rather than queued.
            Log.Info($"clipboard confirmation dialog failed: {e.Message}");
            DenyClipboardRequest(state);
            return;
        }

        Log.Info($"clipboard confirmation result confirmed={result.Confirmed} remember={result.Remember}");
        Focus(FocusState.Programmatic);
        if (!result.Confirmed)
        {
            DenyClipboardRequest(state);
            return;
        }
        CompleteConfirmed(state, request, result.Remember);
    }
}
