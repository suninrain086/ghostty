using Microsoft.UI.Dispatching;

namespace Ghostty.Features.Terminal;

/// Undo for closing tabs and windows, as in the macOS host's
/// ExpiringUndoManager: each entry stays available for undo-timeout,
/// then expires and releases what it was holding (the closed terminals,
/// which keep running until then). UI thread only.
internal sealed class ExpiringUndoManager
{
    private sealed class Entry
    {
        public required string Name;
        public required Func<Action?> Undo;
        public required Action Expire;
        public DispatcherQueueTimer? Timer;
    }

    private readonly DispatcherQueue _dispatcher;
    private readonly List<Entry> _undo = [];
    private readonly List<(string Name, Action Redo)> _redo = [];

    public ExpiringUndoManager(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Count > 0 ? _undo[^1].Name : null;

    /// Register an undoable operation. undo performs it and returns the
    /// redo action, if any. expire releases its resources once it can no
    /// longer be undone; it runs right away when the timeout is zero.
    public void Register(string name, TimeSpan timeout, Func<Action?> undo, Action expire)
    {
        _redo.Clear();
        if (timeout <= TimeSpan.Zero)
        {
            expire();
            return;
        }

        var entry = new Entry { Name = name, Undo = undo, Expire = expire };
        var timer = _dispatcher.CreateTimer();
        timer.Interval = timeout;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (_undo.Remove(entry)) entry.Expire();
        };
        entry.Timer = timer;
        _undo.Add(entry);
        timer.Start();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        entry.Timer?.Stop();
        var redo = entry.Undo();
        if (redo is not null) _redo.Add((entry.Name, redo));
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var (_, redo) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        // Redoing closes again, which registers a new undo entry; keep the
        // rest of the redo stack across that.
        var rest = _redo.ToList();
        redo();
        _redo.Clear();
        _redo.AddRange(rest);
    }

    /// Expire everything now (app shutdown).
    public void ExpireAll()
    {
        var entries = _undo.ToList();
        _undo.Clear();
        _redo.Clear();
        foreach (var e in entries)
        {
            e.Timer?.Stop();
            e.Expire();
        }
    }
}
