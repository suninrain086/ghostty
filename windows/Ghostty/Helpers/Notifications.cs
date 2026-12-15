using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Ghostty.Helpers;

/// Desktop notifications (OSC 9 / OSC 777, command finished) as Windows
/// toasts through the Windows App SDK. An unpackaged app gets an identity
/// from AppNotificationManager.Register; clicking a toast brings Ghostty
/// back and focuses the terminal that sent it.
internal static class Notifications
{
    private static bool _registered;
    private static bool _failed;

    /// Called with the terminal id from a clicked toast.
    public static event Action<string>? Activated;

    public static void Register()
    {
        if (_registered || _failed) return;
        try
        {
            var mgr = AppNotificationManager.Default;
            mgr.NotificationInvoked += (_, args) =>
            {
                if (args.Arguments.TryGetValue("surface", out var id)) Activated?.Invoke(id);
            };
            mgr.Register();
            _registered = true;
        }
        catch (Exception e)
        {
            _failed = true;
            Log.Info($"notifications unavailable: {e.Message}");
        }
    }

    public static void Unregister()
    {
        if (!_registered) return;
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch
        {
        }
        _registered = false;
    }

    public static void Show(string title, string body, string surfaceId)
    {
        Register();
        if (!_registered) return;
        try
        {
            var n = new AppNotificationBuilder()
                .AddArgument("surface", surfaceId)
                .AddText(string.IsNullOrEmpty(title) ? "Ghostty" : title)
                .AddText(body)
                .BuildNotification();
            AppNotificationManager.Default.Show(n);
        }
        catch (Exception e)
        {
            Log.Info($"notification failed: {e.Message}");
        }
    }
}
