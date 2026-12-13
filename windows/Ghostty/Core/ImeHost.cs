using System.Text;
using Ghostty.Helpers;
using Windows.Foundation;
using Windows.UI.Text.Core;

namespace Ghostty.Core;

/// Input method support (Chinese, Japanese, Korean IMEs) for a terminal,
/// built on the Text Services Framework through CoreTextEditContext.
///
/// WinUI only connects IMEs to its own text controls. A custom control like
/// the terminal has to provide a text store itself, which is what
/// CoreTextEditContext is: the IME edits a small buffer we own, and we
/// mirror it into the terminal.
///
///   - While composing, the buffer holds the composition. It is shown in
///     the terminal with ghostty_surface_preedit (drawn at the cursor, as
///     on other platforms) instead of inside any IME window.
///   - When the composition completes, the buffer's text is committed to
///     the terminal as typed text and the buffer is emptied, so it never
///     holds more than the current composition.
///   - LayoutRequested is answered with the terminal cursor's position
///     (ghostty_surface_ime_point), which is where the IME puts its
///     candidate window.
///
/// Plain keys that need no composition never reach this class: with no
/// composition active the IME passes them on as normal key events.
///
/// Everything runs on the UI thread.
internal sealed unsafe class ImeHost : IDisposable
{
    private readonly CoreTextEditContext _ctx;
    private readonly Func<nint> _surface;
    private readonly Func<Rect> _surfaceScreenBounds;
    private readonly Func<double> _scale;
    private readonly Action<string> _commit;

    /// What the IME has edited. Only ever the current composition.
    private readonly StringBuilder _buffer = new();
    private CoreTextRange _selection;
    private bool _composing;
    private bool _focused;

    /// True while the IME is composing (preedit is showing).
    public bool Composing => _composing;

    public ImeHost(
        Func<nint> surface,
        Func<Rect> surfaceScreenBounds,
        Func<double> scale,
        Action<string> commit)
    {
        _surface = surface;
        _surfaceScreenBounds = surfaceScreenBounds;
        _scale = scale;
        _commit = commit;

        var mgr = CoreTextServicesManager.GetForCurrentView();
        _ctx = mgr.CreateEditContext();
        _ctx.InputScope = CoreTextInputScope.Default;
        _ctx.InputPaneDisplayPolicy = CoreTextInputPaneDisplayPolicy.Manual;

        _ctx.TextRequested += OnTextRequested;
        _ctx.SelectionRequested += OnSelectionRequested;
        _ctx.TextUpdating += OnTextUpdating;
        _ctx.SelectionUpdating += OnSelectionUpdating;
        _ctx.FormatUpdating += (_, _) => { };
        _ctx.LayoutRequested += OnLayoutRequested;
        _ctx.CompositionStarted += OnCompositionStarted;
        _ctx.CompositionCompleted += OnCompositionCompleted;
        _ctx.FocusRemoved += (_, _) => _focused = false;
    }

    public void FocusEnter()
    {
        if (_focused) return;
        _focused = true;
        _ctx.NotifyFocusEnter();
    }

    public void FocusLeave()
    {
        if (!_focused) return;
        _focused = false;
        _ctx.NotifyFocusLeave();
        Reset();
    }

    /// Tell the IME the cursor may have moved, so its next layout request
    /// (and the candidate window) follows it. The IME only asks for the
    /// layout when we say it changed, so this must be called whenever the
    /// cursor can move, composing or not.
    public void NotifyLayoutChanged()
    {
        if (_focused) _ctx.NotifyLayoutChanged();
    }

    //---------------------------------------------------------------
    // Text store

    private void OnTextRequested(CoreTextEditContext sender, CoreTextTextRequestedEventArgs args)
    {
        var range = args.Request.Range;
        int start = Math.Clamp(range.StartCaretPosition, 0, _buffer.Length);
        int end = Math.Clamp(range.EndCaretPosition, start, _buffer.Length);
        args.Request.Text = _buffer.ToString(start, end - start);
    }

    private void OnSelectionRequested(CoreTextEditContext sender, CoreTextSelectionRequestedEventArgs args)
    {
        args.Request.Selection = _selection;
    }

    private void OnSelectionUpdating(CoreTextEditContext sender, CoreTextSelectionUpdatingEventArgs args)
    {
        _selection = args.Selection;
    }

    private void OnTextUpdating(CoreTextEditContext sender, CoreTextTextUpdatingEventArgs args)
    {
        var range = args.Range;
        int start = Math.Clamp(range.StartCaretPosition, 0, _buffer.Length);
        int end = Math.Clamp(range.EndCaretPosition, start, _buffer.Length);
        _buffer.Remove(start, end - start);
        _buffer.Insert(start, args.Text);
        _selection = args.NewSelection;

        if (_composing)
        {
            SetPreedit(_buffer.ToString());
            _ctx.NotifyLayoutChanged();
            return;
        }

        // Text that arrived without a composition (some IMEs commit
        // punctuation and full-width characters directly): send it now.
        FlushBuffer();
    }

    //---------------------------------------------------------------
    // Composition

    private void OnCompositionStarted(CoreTextEditContext sender, CoreTextCompositionStartedEventArgs args)
    {
        _composing = true;
        // The cursor has usually moved since the IME last asked (new
        // prompt, output); have it ask again before showing candidates.
        _ctx.NotifyLayoutChanged();
    }

    private void OnCompositionCompleted(CoreTextEditContext sender, CoreTextCompositionCompletedEventArgs args)
    {
        _composing = false;
        SetPreedit(null);
        if (args.IsCanceled)
        {
            Reset();
            return;
        }
        FlushBuffer();
    }

    /// Commit the buffer to the terminal and empty it.
    private void FlushBuffer()
    {
        if (_buffer.Length == 0) return;
        string text = _buffer.ToString();
        int oldLength = _buffer.Length;
        _buffer.Clear();
        _selection = new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = 0 };
        // Keep the IME's view of the store in sync with the now empty buffer.
        _ctx.NotifyTextChanged(
            new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = oldLength },
            0,
            _selection);
        _commit(text);
    }

    private void Reset()
    {
        _composing = false;
        SetPreedit(null);
        if (_buffer.Length == 0) return;
        int oldLength = _buffer.Length;
        _buffer.Clear();
        _selection = new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = 0 };
        _ctx.NotifyTextChanged(
            new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = oldLength },
            0,
            _selection);
    }

    private void SetPreedit(string? text)
    {
        nint surface = _surface();
        if (surface == 0) return;
        if (string.IsNullOrEmpty(text))
        {
            Native.ghostty_surface_preedit(surface, null, 0);
            return;
        }
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        fixed (byte* p = utf8)
            Native.ghostty_surface_preedit(surface, p, (nuint)utf8.Length);
    }

    //---------------------------------------------------------------
    // Layout (candidate window position)

    private void OnLayoutRequested(CoreTextEditContext sender, CoreTextLayoutRequestedEventArgs args)
    {
        nint surface = _surface();
        if (surface == 0) return;

        double x, y, w, h;
        Native.ghostty_surface_ime_point(surface, &x, &y, &w, &h);

        // ime_point is in DIPs relative to the surface: x is the cursor
        // cell midpoint, y its bottom, h the cell height. The IME wants
        // screen coordinates; LayoutBounds (in DIPs) is the documented
        // input for desktop apps, and it scales them itself.
        // LayoutBounds is in physical screen pixels for desktop windows
        // (measured: DIP values put the candidate window at 1/scale of the
        // intended spot), so convert from DIPs.
        double s = _scale();
        Rect origin = _surfaceScreenBounds();
        var text = new Rect(
            (origin.X + x) * s,
            (origin.Y + y - h) * s,
            Math.Max(w, 1) * s,
            h * s);
        args.Request.LayoutBounds.TextBounds = text;
        args.Request.LayoutBounds.ControlBounds = new Rect(
            origin.X * s, origin.Y * s, origin.Width * s, origin.Height * s);
    }

    public void Dispose()
    {
        FocusLeave();
    }
}
