using System.Text.Json;
using System.Text.Json.Nodes;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Device;
using SkiaSharp;

namespace Dockhand.Core.Connect;

/// <summary>
/// A key whose action belongs to a connected app (id <c>app.{app}.{action}</c>). Presses and knob
/// turns go to the app; what the key shows is what the app pushed (or, for a plain action, its icon
/// and the key's text). One class serves every app, so Dockhand needs no code for them.
/// </summary>
public sealed class ExternalAction(ConnectHub? hub = null) : DeckAction
{
    private static readonly TimeSpan MinRedraw = TimeSpan.FromMilliseconds(100);

    private string _actionId = "";
    private string _app = "";
    private ConnectActionDef? _preview;
    private JsonElement? _saved;
    private string? _instance;
    private Timer? _redrawTimer;
    private long _lastRedraw;
    private bool _visible;

    internal override void BindSettings(JsonElement? settings) => _saved = settings?.Clone();

    /// <summary>Called right after creation with the slot's action id; <paramref name="registration"/> is what the editor or runtime knows about it.</summary>
    public void Bind(string actionId, DeckActionRegistration? registration)
    {
        _actionId = actionId;
        _app = ConnectCatalog.Split(actionId)?.App ?? "";
        _preview = registration?.External;
    }

    private string ActionName => ConnectCatalog.Split(_actionId)?.Action ?? "";

    private ConnectActionDef? Def => hub?.FindAction(_app, ActionName) ?? _preview;

    /// <summary>The key's saved options fitted to the app's current schema.</summary>
    private JsonObject Options() =>
        Def is { } def ? ConnectValidator.Normalize(def, _saved, name => hub?.List(_app, name)) : [];

    private string ControlName => $"{ControlType}{Control.Index}";

    private string ControlType => Control.Type.ToString().ToLowerInvariant();

    private ConnectHub.Placed PlacedAs(string instance, string action, Func<JsonObject> options) =>
        new(action, instance, options, ControlType, Control.Index);

    public override Task OnAppearAsync()
    {
        _visible = true;
        if (hub is null || !ConnectCatalog.Split(_actionId).HasValue)
            return Task.CompletedTask;
        _instance = $"{Deck.CurrentPage}:{ControlName}";
        hub.StateChanged += OnStateChanged;
        hub.ActionsChanged += OnActionsChanged;
        hub.KeyAppeared(_app, PlacedAs(_instance, ActionName, Options));
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        _visible = false;
        if (hub is null || _instance is null)
            return Task.CompletedTask;
        hub.StateChanged -= OnStateChanged;
        hub.ActionsChanged -= OnActionsChanged;
        hub.KeyLeft(_app, _instance);
        _redrawTimer?.Dispose();
        _redrawTimer = null;
        return Task.CompletedTask;
    }

    private void OnActionsChanged(string app)
    {
        if (app == _app)
            Redraw();
    }

    /// <summary>At most ten redraws a second, however fast the app pushes; the last push always lands.</summary>
    private void OnStateChanged(string app, string? instance)
    {
        if (app != _app || (instance is not null && instance != _instance) || !_visible)
            return;
        var now = Environment.TickCount64;
        var wait = MinRedraw - TimeSpan.FromMilliseconds(now - _lastRedraw);
        if (wait <= TimeSpan.Zero)
        {
            _lastRedraw = now;
            Redraw();
            return;
        }
        _redrawTimer ??= new Timer(_ =>
        {
            _lastRedraw = Environment.TickCount64;
            if (_visible)
                Redraw();
        });
        _redrawTimer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    public override async Task OnKeyDownAsync()
    {
        var instance = _instance ?? $"multi:{ControlName}"; // pressed by a multi-action: no key of its own
        if (hub is null || Def is not { } def)
        {
            ShowAlert();
            return;
        }
        var options = Options();
        if (ConnectValidator.Missing(def, options).Count > 0)
        {
            ShowAlert(); // an option the app needs is not filled in yet
            return;
        }
        if (!await hub.EnsureOnlineAsync(_app, TimeSpan.FromSeconds(10)))
        {
            ShowAlert();
            return;
        }
        hub.Emit(_app, ConnectHub.EventFor("press", PlacedAs(instance, def.Id, () => options)));
    }

    public override Task OnTurnAsync(int ticks)
    {
        if (hub is null || _instance is null || Def is not { } def || !hub.IsOnline(_app))
            return Task.CompletedTask;
        var options = Options();
        hub.Emit(_app, ConnectHub.EventFor("turn", PlacedAs(_instance, def.Id, () => options), ticks));
        return Task.CompletedTask;
    }

    /// <summary>How a menu lists this action: the key text, the accent colour and the icon.</summary>
    public override ActionFace? Face
    {
        get
        {
            if (Def is not { } def)
                return null;
            var options = Options();
            var hex = Str(options, "accent") ?? Str(options, "color");
            var color = hex is not null && ConnectValidator.IsColor(hex) ? KeyCanvas.Color(hex) : Theme.Accent;
            var icon = Str(options, "icon") ?? def.Icon;
            return new ActionFace(Str(options, "label") ?? Title ?? def.Name, color, icon is null ? null : (c, x, y, size) => c.Icon(icon, x, y, size, color));
        }
    }

    /// <summary>What this key shows right now, for a key group that shows the app's display across several keys.</summary>
    public GroupAppFace? GroupFace()
    {
        var def = Def;
        var options = Options();
        var state = hub is not null && _instance is not null ? hub.StateOf(_app, _instance) : null;
        var color = state?.Color ?? Str(options, "accent") ?? Str(options, "color");
        return new GroupAppFace(state?.Title ?? Title ?? Str(options, "label") ?? def?.Name ?? _actionId, state?.Value, state?.Progress,
            state?.Icon ?? Str(options, "icon") ?? def?.Icon, color is not null && ConnectValidator.IsColor(color) ? color : null, state?.Badge);
    }

    public override void RenderPlaceholder(KeyCanvas c) => Draw(c, live: false);

    public override void Render(KeyCanvas c) => Draw(c, live: true);

    /// <summary>A text option by name; null if there is none or it is not text.</summary>
    private static string? Str(JsonObject options, string key) =>
        options[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private void Draw(KeyCanvas c, bool live)
    {
        var def = Def;
        var options = Options();
        var state = live && hub is not null && _instance is not null ? hub.StateOf(_app, _instance) : null;
        var accentHex = state?.Color ?? Str(options, "accent") ?? Str(options, "color");
        var accent = accentHex is not null && ConnectValidator.IsColor(accentHex) ? KeyCanvas.Color(accentHex) : Theme.Accent;
        var title = state?.Title ?? Title ?? Str(options, "label") ?? def?.Name ?? _actionId;
        var icon = state?.Icon ?? Str(options, "icon") ?? def?.Icon;
        var offline = live && hub is not null && def is not null && !hub.IsOnline(_app) && hub.LaunchOf(_app) is null;
        var needsSetup = def is not null && ConnectValidator.Missing(def, options).Count > 0;

        c.Surface(accent, emphasis: state?.Busy == true ? 1 : 0);
        if (state?.Busy == true)
            c.AccentPill(accent);

        var bottom = offline || needsSetup ? 112f : 136f;
        if (state?.Value is { Length: > 0 } value)
        {
            if (state.Progress is { } progress)
            {
                const float cy = 62, r = 38;
                c.Arc(KeyCanvas.Center, cy, r, 0, 360, 9, Theme.Track);
                if (progress > 0)
                    c.Arc(KeyCanvas.Center, cy, r, -90, (float)(360 * progress), 9, accent);
                c.Text(c.Fit(value, 64, 26, FontWeight.Bold), KeyCanvas.Center, cy + 9, 26, Theme.Text, FontWeight.Bold);
                c.Text(c.Fit(title, 128, 19, FontWeight.SemiBold), KeyCanvas.Center, bottom - 8, 19, Theme.Dim, FontWeight.SemiBold);
            }
            else
            {
                var hasIcon = icon is not null && c.Icon(icon, KeyCanvas.Center, 34, 34, accent);
                var size = value.Length > 5 ? 32f : 44f;
                c.Text(c.Fit(value, 128, size, FontWeight.Bold), KeyCanvas.Center, hasIcon ? 88 : 80, size, Theme.Text, FontWeight.Bold);
                c.Text(c.Fit(title, 128, 19, FontWeight.SemiBold), KeyCanvas.Center, bottom - 8, 19, Theme.Dim, FontWeight.SemiBold);
            }
        }
        else
        {
            c.IconAndLabel((x, y, s) =>
            {
                if (icon is null || !c.Icon(icon, x, y, s, accent))
                    c.Text((title.Length > 0 ? title[..1] : "?").ToUpperInvariant(), x, y + s * 0.3f, s * 0.9f, accent, FontWeight.Bold);
            }, title, Theme.Text, bottom: bottom);
        }

        if (state?.Badge is { Length: > 0 } badge)
            c.Badge(badge, 6, accent, KeyCanvas.Ink, 14);
        if (needsSetup)
            c.Status("set up", 130, Theme.Warn, Theme.Warn);
        else if (offline)
            c.Status("offline", 130, Theme.Dim, Theme.Dim);
    }
}
