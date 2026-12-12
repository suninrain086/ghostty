using System.Text;
using Ghostty.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Ghostty.Features.ClipboardConfirmation;

/// The clipboard confirmation prompt: unsafe pastes, and programs that
/// read or write the clipboard (OSC 52, Kitty clipboard protocol).
/// Mirrors ClipboardConfirmationView in the macOS host.
internal static class ClipboardConfirmationDialog
{
    public enum Kind
    {
        Paste,
        Read,
        Write,
    }

    public sealed record Result(bool Confirmed, bool Remember);

    /// Show the prompt over the given element's window.
    public static async Task<Result> ShowAsync(XamlRoot root, Request request)
    {
        var kind = request.Kind;
        var message = kind switch
        {
            Kind.Paste => "Pasting this text to the terminal may be dangerous as it looks like some commands may be executed.",
            Kind.Read => "An application is attempting to read from the clipboard.\nThe current clipboard contents are shown below.",
            _ => "An application is attempting to write to the clipboard.\nThe content to write is shown below.",
        };

        var preview = new TextBox
        {
            Text = request.DisplayText,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            MinHeight = 120,
            MaxHeight = 320,
            IsTabStop = false,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(preview, ScrollBarVisibility.Auto);

        var remember = new CheckBox
        {
            Content = "Remember this choice for the session",
            Visibility = request.CanRemember ? Visibility.Visible : Visibility.Collapsed,
        };

        var content = new StackPanel { Spacing = 12, MinWidth = 420 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(preview);
        content.Children.Add(remember);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Warning: potentially unsafe clipboard access",
            Content = content,
            PrimaryButtonText = kind == Kind.Paste ? "Paste" : "Allow",
            CloseButtonText = kind == Kind.Paste ? "Cancel" : "Deny",
            // Safe choice is the default: Enter does not paste.
            DefaultButton = ContentDialogButton.Close,
        };

        var result = await dialog.ShowAsync();
        bool confirmed = result == ContentDialogResult.Primary;
        return new Result(confirmed, confirmed && remember.IsChecked == true);
    }
}

/// An owned copy of a ghostty_clipboard_confirm_s. libghostty's pointers
/// are only valid during the callback, but the dialog is async.
internal sealed class Request
{
    public required ClipboardConfirmationDialog.Kind Kind { get; init; }
    public required IReadOnlyList<(string Mime, byte[] Data)> Contents { get; init; }
    public required IReadOnlyList<string> Available { get; init; }
    public required bool CanRemember { get; init; }

    /// Text shown in the dialog: the text/plain representation, or a
    /// summary of what would be disclosed.
    public string DisplayText
    {
        get
        {
            foreach (var (mime, data) in Contents)
                if (mime == "text/plain") return Encoding.UTF8.GetString(data);
            return string.Join("\n", Contents.Select(c => $"{c.Mime} ({c.Data.Length} bytes)"));
        }
    }

    public static unsafe Request From(Native.ClipboardConfirm* c, int request)
    {
        var contents = new List<(string, byte[])>();
        for (nuint i = 0; i < c->ContentsLen; i++)
        {
            var e = c->Contents[i];
            var mime = Native.Utf8(e.Mime) ?? "";
            var data = new ReadOnlySpan<byte>(e.Data, checked((int)e.Len)).ToArray();
            contents.Add((mime, data));
        }

        var available = new List<string>();
        for (nuint i = 0; i < c->AvailableLen; i++)
            available.Add(Native.Utf8(c->Available[i]) ?? "");

        // The Kitty protocol's "name" field is attacker-controlled and is
        // deliberately not shown (same as macOS).
        var kind = request switch
        {
            Native.CLIPBOARD_REQUEST_PASTE => ClipboardConfirmationDialog.Kind.Paste,
            Native.CLIPBOARD_REQUEST_OSC_52_WRITE or Native.CLIPBOARD_REQUEST_KITTY_WRITE => ClipboardConfirmationDialog.Kind.Write,
            _ => ClipboardConfirmationDialog.Kind.Read,
        };

        return new Request
        {
            Kind = kind,
            Contents = contents,
            Available = available,
            CanRemember = c->CanRemember != 0,
        };
    }
}
