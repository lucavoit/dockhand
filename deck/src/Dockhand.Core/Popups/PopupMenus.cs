using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Core.Services;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Core.Popups;

/// <summary>
/// Shows one menu at a time. Any control's press opens it; the menu's knob turns to change the
/// choice, and pressing that knob or the end of a short timer confirms it. Pressing the control
/// that opened it closes it again. The hardware sends no turns while a knob is held down, so
/// "visible while held" isn't possible.
/// </summary>
public sealed class PopupMenus : IDisposable
{
    private const int FrameMs = 33, IdleFrameMs = 250;
    private const float FadeMs = 110;
    private const long ConfirmedMs = 280;
    private const long ErrorMs = 4000;
    private const long NoteMs = 1200;

    private readonly IReadOnlyList<PopupMenuRegistration> _kinds;
    private readonly IServiceProvider _provider;
    private readonly ServiceSupervisor _supervisor;
    private readonly IPopupDisplay _display;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Timer _timer;

    private PopupMenu? _menu;
    private readonly HashSet<Control> _taken = []; // pressed for a menu, so the release belongs to it too
    private Control _opener, _knob;
    private long _openedAt, _closesAt, _span, _wait, _lastInput;
    private KeyStyle? _style;
    private SkiaSharp.SKColor _accent;
    private bool _confirmed;
    private bool _visible;

    public PopupMenus(IEnumerable<PopupMenuRegistration> kinds, IServiceProvider provider, ServiceSupervisor supervisor,
        IPopupDisplay display, ILogger<PopupMenus> log)
    {
        _kinds = [.. kinds];
        _provider = provider;
        _supervisor = supervisor;
        _display = display;
        _log = log;
        _timer = new Timer(_ => Tick());
    }

    /// <summary>True while a menu waits for a choice.</summary>
    public bool IsOpen { get { lock (_gate) return _menu is not null and not NoteMenu && !_confirmed; } }

    /// <summary>Says something on the screen for a moment, for controls without a screen. An open menu is more important.</summary>
    public void Note(ActionFace face, string detail, KeyStyle? style = null)
    {
        lock (_gate)
        {
            if (_menu is not null and not NoteMenu || !_display.IsAvailable)
                return;
            _openedAt = Environment.TickCount64;
            (_style, _accent) = (style, face.Color);
            Show(new NoteMenu(face, detail), NoteMs);
        }
    }

    public PopupMenuRegistration? Kind(string? show) =>
        _kinds.FirstOrDefault(k => string.Equals(k.Id, show, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Handles an input if it belongs to a menu. False = the control does its normal job.
    /// <paramref name="name"/> and <paramref name="opens"/> are the menu this control opens, if any,
    /// and <paramref name="style"/> is how the control looks; the menu's own style wins over it.
    /// A turn opens it only with <paramref name="onTurn"/>, and already moves the choice.
    /// </summary>
    public bool Handle(InputEvent input, string? name, DeckMenu? opens, KeyStyle? style = null, bool onTurn = false)
    {
        lock (_gate)
        {
            if (input.Kind == InputKind.Up)
                return _taken.Remove(input.Control);
            var taken = HandleLocked(input, name, opens, style, onTurn);
            if (input.Kind == InputKind.Down)
                _ = taken ? _taken.Add(input.Control) : _taken.Remove(input.Control);
            return taken;
        }
    }

    private bool HandleLocked(InputEvent input, string? name, DeckMenu? opens, KeyStyle? style, bool onTurn)
    {
        if (_menu is NoteMenu)
            Close(); // only says something, so it never takes an input
        if (_menu is { } menu)
        {
            if (input.Control == _knob)
            {
                if (_confirmed)
                    return true; // still turning or pressing for the choice that was just taken
                if (input.Kind == InputKind.Down)
                {
                    _log.LogInformation("Menu: {Knob} pressed after {Ms} ms, takes the choice", input.Control, Environment.TickCount64 - _openedAt);
                    Choose(pressed: true);
                }
                else
                {
                    menu.Turn(input.Delta);
                    Restart(_wait);
                }
                return true;
            }
            if (input.Kind == InputKind.Down && !_confirmed)
            {
                _log.LogInformation("Menu closed by {Control} after {Ms} ms", input.Control, Environment.TickCount64 - _openedAt);
                Close(); // something else was pressed: drop the choice
                if (input.Control == _opener)
                    return true;
            }
        }
        if (input.Kind != InputKind.Down && (!onTurn || IsOpen) || string.IsNullOrEmpty(name))
            return false; // turning another knob must not replace an open menu
        var kind = Kind(opens?.Show);
        if (opens is null || kind is null || !_display.IsAvailable)
        {
            _log.LogWarning("{Control} can't open menu '{Menu}': {Reason}", input.Control, name,
                opens is null ? "there is no menu with that name" : kind is null ? $"unknown kind '{opens.Show}'" : "menus can't be shown here");
            return false;
        }
        _log.LogInformation("{Control} opens menu '{Menu}', turned with {Knob}", input.Control, name, Control.Knob(opens.Knob));
        Open(input.Control, kind, name, opens, style);
        if (input.Kind == InputKind.Turn && input.Control == _knob)
            _menu!.Turn(input.Delta);
        return true;
    }

    /// <summary>Closes the menu without choosing anything (page change, lock, unplugged).</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            if (_menu is not null)
                Close();
        }
    }

    private void Open(Control opener, PopupMenuRegistration kind, string name, DeckMenu settings, KeyStyle? style)
    {
        _style = KeyStyle.Merge(style, settings.Style);
        _accent = kind.AccentOf(settings);
        foreach (var type in Dependencies.ServiceTypes(kind.Type))
        {
            if (_supervisor.Services.FirstOrDefault(s => s.GetType() == type) is { } service)
                _ = service.EnsureStartedAsync().ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // the menu shows what is wrong
        }
        var menu = (PopupMenu)ActivatorUtilities.CreateInstance(_provider, kind.Type);
        menu.Bind(name, settings);
        // Not in the constructor: the runtime needs this class to be created itself.
        menu.Press = (action, title) => _provider.GetRequiredService<DeckRuntime>()
            .PressAsync(action.Action, action.Settings, flash: ok => { if (!ok) Fail($"{title} failed"); });
        _wait = settings.Seconds <= 0 ? 0 : Math.Min(settings.Seconds, 60) * 1000L;
        (_opener, _knob) = (opener, Control.Knob(settings.Knob));
        _openedAt = Environment.TickCount64;
        Show(menu, _wait);
    }

    private void Show(PopupMenu menu, long span)
    {
        _menu = menu;
        _confirmed = false;
        Restart(span);
    }

    /// <summary>Starts the time over; 0 = no end.</summary>
    private void Restart(long span)
    {
        _span = span;
        _lastInput = Environment.TickCount64;
        _closesAt = span == 0 ? long.MaxValue : _lastInput + span;
        _timer.Change(0, FrameMs);
    }

    private void Choose(bool pressed)
    {
        var work = _menu!.Choose(pressed);
        if (work is null)
        {
            Close();
            return;
        }
        // The frame lights up for a moment, so it is clear that the choice was taken.
        _confirmed = true;
        _closesAt = Environment.TickCount64 + ConfirmedMs;
        _ = RunAsync(work);
    }

    private async Task RunAsync(Func<Task> work)
    {
        try
        {
            await Task.Run(work);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "The choice in the menu failed");
            Fail(ex.GetBaseException().Message);
        }
    }

    /// <summary>Tells why a choice failed, unless a menu is open again already.</summary>
    private void Fail(string message)
    {
        lock (_gate)
        {
            if (_menu is not null and not NoteMenu && !_confirmed)
                return;
            _openedAt = Environment.TickCount64;
            Show(new MessageMenu(message), ErrorMs);
        }
    }

    private void Close()
    {
        _menu = null;
        _confirmed = false;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        if (_visible)
            _display.Hide();
        _visible = false;
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_menu is not { } menu)
                return;
            var now = Environment.TickCount64;
            if (now >= _closesAt)
            {
                if (_confirmed)
                {
                    Close();
                    return;
                }
                try
                {
                    Choose(pressed: false);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "The menu failed");
                    Close();
                }
                if (_menu is null)
                    return;
            }
            var left = _confirmed || _span == 0 || menu is NoteMenu ? 0 : Math.Clamp((_closesAt - now) / (float)_span, 0, 1);
            _visible = true;
            _display.Show(new PopupPicture(menu.Size, menu.Round, Math.Clamp((now - _openedAt) / FadeMs, 0.15f, 1), left, _confirmed, canvas =>
            {
                // The display draws on its own thread.
                lock (_gate)
                    menu.Draw(canvas);
            }, _style, _accent));
            if (_span == 0 && now - _lastInput > 1000)
                _timer.Change(IdleFrameMs, IdleFrameMs); // may stay open for long: only a song's progress moves
        }
    }

    public void Dispose()
    {
        Cancel();
        _timer.Dispose();
    }

    /// <summary>What a double or long press ran.</summary>
    private sealed class NoteMenu(ActionFace face, string detail) : PopupMenu
    {
        public override SKSize Size => new(290, 76);
        public override void Turn(int delta) { }

        public override void Draw(KeyCanvas canvas)
        {
            if (face.Icon is { } icon)
                icon(canvas, 42, Size.Height / 2, 36);
            else
                canvas.Circle(42, Size.Height / 2, 9, face.Color);
            var room = Size.Width - 74 - 18;
            canvas.Text(canvas.Fit(face.Label, room, 18, FontWeight.SemiBold), 74, 36, 18, Theme.Text, FontWeight.SemiBold, SKTextAlign.Left);
            canvas.Text(canvas.Fit(detail, room, 13), 74, 56, 13, Theme.Dim, FontWeight.Regular, SKTextAlign.Left);
        }
    }

    /// <summary>Tells why a choice failed.</summary>
    private sealed class MessageMenu(string message) : PopupMenu
    {
        public override SKSize Size => new(330, 96);
        public override void Turn(int delta) { }

        public override void Draw(KeyCanvas canvas)
        {
            var lines = canvas.Wrap(message, Size.Width - 40, 16, 2, FontWeight.SemiBold);
            var y = Size.Height / 2 + 6 - (lines.Count - 1) * 11;
            foreach (var line in lines)
            {
                canvas.Text(line, Size.Width / 2, y, 16, Actions.Theme.Error, FontWeight.SemiBold);
                y += 22;
            }
        }
    }
}
