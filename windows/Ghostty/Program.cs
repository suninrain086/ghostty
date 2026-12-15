using Ghostty.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace Ghostty.App;

/// Entry point. Ghostty runs as one process: a second launch (the jump
/// list, the Explorer "Open in Ghostty" menu, running ghostty.exe again)
/// hands its command line to the running instance, which opens a window
/// or tab for it, and exits. This replaces the XAML-generated Main
/// (DISABLE_XAML_GENERATED_MAIN).
public static class Program
{
    private const string InstanceKey = "ghostty-main";

    /// Raised on the UI thread when another launch was redirected here,
    /// with its command line arguments.
    public static event Action<string[]>? Redirected;

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var main = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!main.IsCurrent)
        {
            // Pass our activation to the running instance and quit. The
            // running one gets an Activated event; let it take the
            // foreground so its window can come to the front.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Win32.AllowSetForegroundWindow(-1);
            main.RedirectActivationToAsync(activation).AsTask().Wait();
            return 0;
        }
        main.Activated += (_, e) => OnRedirected(e);

        Microsoft.UI.Xaml.Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new GhosttyApplication();
        });
        return 0;
    }

    private static DispatcherQueue? _ui;

    /// Called by the app once the UI thread exists.
    internal static void SetDispatcher(DispatcherQueue ui) => _ui = ui;

    private static void OnRedirected(AppActivationArguments e)
    {
        string[] args = [];
        if (e.Kind == ExtendedActivationKind.Launch &&
            e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
            args = SplitArgs(launch.Arguments);
        _ui?.TryEnqueue(() => Redirected?.Invoke(args));
    }

    /// Split a Windows command line tail into arguments (quotes group).
    internal static string[] SplitArgs(string? line)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(line)) return [];
        var cur = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any || cur.Length > 0) result.Add(cur.ToString());
                cur.Clear();
                any = false;
            }
            else
            {
                cur.Append(c);
            }
        }
        if (any || cur.Length > 0) result.Add(cur.ToString());
        return result.ToArray();
    }
}
