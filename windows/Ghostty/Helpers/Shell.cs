using System.Diagnostics;

namespace Ghostty.Helpers;

/// Opening URLs and files with the user's default handler.
internal static class Shell
{
    /// Open a URL from terminal content (OSC 8 links, detected URLs).
    /// Only well-known schemes are passed to the shell; anything else
    /// could be a command string and is refused.
    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "mailto" or "file"))
        {
            // A bare existing path (a file name the terminal detected).
            if (Path.IsPathFullyQualified(url) && Path.Exists(url))
            {
                Launch(url);
                return;
            }
            Log.Info($"refusing to open {url}");
            return;
        }
        Launch(uri.IsFile ? uri.LocalPath : url);
    }

    /// Open a local file with its associated program. Files with no
    /// association (like Ghostty's extensionless config) open in Notepad.
    public static void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            Log.Info($"open file: {path} does not exist");
            return;
        }
        if (string.IsNullOrEmpty(Path.GetExtension(path)))
        {
            Launch("notepad.exe", path);
            return;
        }
        Launch(path);
    }

    private static void Launch(string target, string? argument = null)
    {
        try
        {
            var psi = argument is null
                ? new ProcessStartInfo(target) { UseShellExecute = true }
                : new ProcessStartInfo(target) { UseShellExecute = true, ArgumentList = { argument } };
            Process.Start(psi);
        }
        catch (Exception e)
        {
            Log.Info($"open {target} failed: {e.Message}");
        }
    }
}
