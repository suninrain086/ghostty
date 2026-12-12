using System.Diagnostics;

namespace Ghostty.Helpers;

/// Host-side log. Writes to the debugger and, when GHOSTTY_WIN_LOG is set
/// to a file path, to that file.
internal static class Log
{
    private static readonly object Lock = new();
    private static readonly StreamWriter? File = Open();

    private static StreamWriter? Open()
    {
        var path = Environment.GetEnvironmentVariable("GHOSTTY_WIN_LOG");
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            return new StreamWriter(path, append: false) { AutoFlush = true };
        }
        catch
        {
            return null;
        }
    }

    public static void Info(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {msg}";
        Debug.WriteLine(line);
        if (File is null) return;
        lock (Lock) File.WriteLine(line);
    }
}
