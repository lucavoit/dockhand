using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Services;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Core.Popups;

/// <summary>
/// Pressing a knob opens its popup, turning it changes the choice, and a second press or the end
/// of a short timer confirms it. The hardware sends no turns while a knob is held down, so
/// "visible while held" isn't possible.
/// </summary>
public sealed class KnobPopups : IDisposable
{
    private const int FrameMs = 33;
    private const float FadeMs = 110;
    private const long ConfirmedMs = 280;
    private const long ErrorMs = 4000;

    private readonly IReadOnlyList<KnobMenuRegistration> _menus;
    private readonly IServiceProvider _provider;
    private readonly ServiceSupervisor _supervisor;
    private readonly IPopupDisplay _display;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Timer _timer;

    private KnobMenu? _menu;
    private Control _knob;
    private long _openedAt, _closesAt, _span, _afterTurn;
    private bool _confirmed;
    private bool _visible;

    public KnobPopups(IEnumerable<KnobMenuRegistration> menus, IServiceProvider provider, ServiceSupervisor supervisor,
        IPopupDisplay display, ILogger<KnobPopups> log)
    {
        _menus = [.. menus];
        _provider = provider;
        _supervisor = supervisor;
        _display = display;
        _log = log;
        _timer = new Timer(_ => Tick());
    }

    /// <summary>True while a popup waits for a choice.</summary>
    public bool IsOpen { get { lock (_gate) return _menu is not null && !_confirmed; } }

    /// <summary>Handles an input if it belongs to a popup. False = the control does its normal job.</summary>
    public bool Handle(InputEvent input, KnobPopup? popup)
    {
        lock (_gate)
        {
            if (_menu is { } menu && !_confirmed)
            {
                if (input.Control == _knob)
                {
                    if (input.Kind == InputKind.Down)
                        Choose(pressed: true);
                    else if (input.Kind == InputKind.Turn)
                    {
                        menu.Turn(input.Delta);
                        Restart(_afterTurn);
                    }
                    return true;
                }
                if (input.Kind == InputKind.Down)
                    Close(); // something else was pressed: drop the choice
            }

            if (input.Control.Type != ControlType.Knob || popup is null || !_display.IsAvailable
                || _menus.FirstOrDefault(m => string.Equals(m.Id, popup.Show, StringComparison.OrdinalIgnoreCase)) is not { } registration)
                return false;
            if (input.Kind == InputKind.Down)
                Open(input.Control, registration, popup);
            return input.Kind != InputKind.Turn; // until it is open, turning keeps its normal job
        }
    }

    /// <summary>Closes the popup without choosing anything (page change, lock, unplugged).</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            if (_menu is not null)
                Close();
        }
    }

    private void Open(Control knob, KnobMenuRegistration registration, KnobPopup popup)
    {
        foreach (var type in Dependencies.ServiceTypes(registration.Type))
        {
            if (_supervisor.Services.FirstOrDefault(s => s.GetType() == type) is { } service)
                _ = service.EnsureStartedAsync().ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // the menu shows what is wrong
        }
        var menu = (KnobMenu)ActivatorUtilities.CreateInstance(_provider, registration.Type);
        menu.Look = popup.Look;
        menu.Only = popup.Items ?? [];
        _afterTurn = Math.Clamp(popup.Seconds, 1, 10) * 1000L;
        _knob = knob;
        _openedAt = Environment.TickCount64;
        Show(menu, 2 * _afterTurn); // time to look before the first turn
    }

    private void Show(KnobMenu menu, long span)
    {
        _menu = menu;
        _confirmed = false;
        Restart(span);
        _timer.Change(0, FrameMs);
    }

    private void Restart(long span)
    {
        _span = span;
        _closesAt = Environment.TickCount64 + span;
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
            _log.LogWarning(ex, "The choice in the knob popup failed");
            lock (_gate)
            {
                if (_menu is not null && !_confirmed)
                    return; // already open again
                _openedAt = Environment.TickCount64;
                Show(new MessageMenu(ex.GetBaseException().Message), ErrorMs);
            }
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
                    _log.LogError(ex, "Knob popup failed");
                    Close();
                }
                if (_menu is null)
                    return;
            }
            var left = _confirmed ? 0 : Math.Clamp((_closesAt - now) / (float)_span, 0, 1);
            _visible = true;
            _display.Show(new PopupPicture(menu.Size, menu.Round, Math.Clamp((now - _openedAt) / FadeMs, 0.15f, 1), left, _confirmed, canvas =>
            {
                // The display draws on its own thread.
                lock (_gate)
                    menu.Draw(canvas);
            }));
        }
    }

    public void Dispose()
    {
        Cancel();
        _timer.Dispose();
    }

    /// <summary>Tells why a choice failed.</summary>
    private sealed class MessageMenu(string message) : KnobMenu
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
