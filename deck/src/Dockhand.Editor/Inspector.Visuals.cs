using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using KeyCanvas = Dockhand.Core.Rendering.KeyCanvas;
using KeyRenderer = Dockhand.Core.Rendering.KeyRenderer;
using KeyStyle = Dockhand.Core.Rendering.KeyStyle;
using LiveKey = Dockhand.Core.Rendering.LiveKey;
using LiveLook = Dockhand.Core.Rendering.LiveLook;
using LiveStateAttribute = Dockhand.Core.Rendering.LiveStateAttribute;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>The parts of the inspector for <see cref="VisualSettings"/>: on a key its live states, under Deck the rest.</summary>
internal sealed partial class Inspector
{
    private void BuildLive(DeckControl control, Slot slot)
    {
        var states = _session.StatesOf(slot);
        if (states.Count == 0)
            return;
        var on = _session.Visuals.LiveStates;
        var card = Folded("live", "Live states", on ? "How this key looks in each state. What you leave empty looks as usual." : "Live states are off. You turn them on under Deck.");
        if (!on)
            return;
        // A color set for the whole key counts for its states too, so it isn't a preset.
        var ownColor = slot.Settings is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: > 0 };
        foreach (var state in states)
        {
            var sample = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), ClipToBounds = true };
            void Show() => sample.Child = new Image { Source = new Bitmap(new MemoryStream(StateSample(states, state, _session.SlotOf(control) ?? slot))) };
            Show();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            head.Children.Add(sample);
            head.Children.Add(new TextBlock { Text = state.Name, FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            card.Children.Add(head);

            static JsonElement? Json(object? value) => value is null ? null : JsonSerializer.SerializeToElement(value);
            var fields = SettingsSchema.ForSettings(typeof(LiveLook)).Select(f => f.Key switch
            {
                "color" => f with { Default = ownColor || state.Color.Length == 0 ? null : Json(state.Color), Description = state.Color.Length == 0 ? "Without one, the project's color." : null },
                "look" => f with { Default = Json(state.Look), Choices = state.Progress ? LiveLook.Measured : LiveLook.Simple },
                _ => f with { Default = Json(state.Pulse) },
            }).ToList();
            var values = slot.Live?.GetValueOrDefault(state.Id) is { } own ? JsonSerializer.SerializeToElement(own, ProfileJson.Options) : (JsonElement?)null;
            var editor = new SettingsEditor(fields, values);
            foreach (var field in fields)
            {
                var input = FieldEditor(editor, field, v =>
                {
                    _session.SetLive(control, state.Id, v);
                    Show();
                });
                card.Children.Add(input);
            }
        }
    }

    /// <summary>A small key in one state, without the action's own picture.</summary>
    private byte[] StateSample(IReadOnlyList<LiveStateAttribute> states, LiveStateAttribute state, Slot slot)
    {
        var style = KeyStyle.Merge(KeyStyle.Merge(_session.Document.Profile.Style, slot.Style), new KeyStyle { Live = new LiveKey(states, slot.Live) });
        return KeyRenderer.RenderPreviewPng(canvas =>
        {
            if (canvas.Live(state.Id, out var shown, state.Color.Length == 0 ? Dockhand.Core.Actions.Theme.Accent : null, state.Progress ? 0.6f : null))
                canvas.Circle(KeyCanvas.Center, KeyCanvas.Center, 24, canvas.IconColor(shown.Color));
        }, size: 80, style);
    }

    /// <summary>The cards under Deck, after the look of all keys.</summary>
    private void BuildVisuals()
    {
        var visuals = _session.Visuals;

        var live = Section("Live states");
        AddForm(live, new VisualSettings { LiveStates = visuals.LiveStates }, v => _session.SetVisuals(x => x.LiveStates = v.LiveStates));

        var theme = visuals.Theme ?? new ThemeSettings();
        var card = Section("Day and night", "Two looks that take turns. They replace the look, text color and background of all keys; a key with its own look keeps it.");
        AddForm(card, theme, v => _session.SetVisuals(x => x.Theme = v),
            f => f.Key == "switch" || theme.Switch == ThemeSettings.ByTime, reloadOn: "switch");
        if (theme.Switch != ThemeSettings.Never)
        {
            void Look(string title, ThemeLook look, Action<ThemeSettings, ThemeLook> assign)
            {
                card.Children.Add(new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 6, 0, 0) });
                AddForm(card, look, v => _session.SetVisuals(x => assign(x.Theme ??= new ThemeSettings(), v)));
            }
            Look("Day", theme.Day, (t, v) => t.Day = v);
            Look("Night", theme.Night, (t, v) => t.Night = v);
        }

        var album = visuals.Album ?? new AlbumSettings();
        AddForm(Section("Album colors"), album, v => _session.SetVisuals(x => x.Album = v), f => f.Key == "keys" || album.Keys != AlbumSettings.None, reloadOn: "keys");

        var motion = Section("Animations");
        AddForm(motion, visuals.Motion ?? new MotionSettings(), v => _session.SetVisuals(x => x.Motion = v));
        var check = Ui.Button("Check my deck's speed", "ghost", _session.Live ? "All keys move for three seconds" : "Start Dockhand to try this");
        check.Name = "CheckSpeed";
        check.IsEnabled = _session.Live;
        check.HorizontalAlignment = HorizontalAlignment.Left;
        var result = Note("");
        result.IsVisible = false;
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            result.IsVisible = true;
            result.Text = "Watch the keys: the bar should move without jumps\u2026";
            var speed = await _session.MeasureSpeedAsync();
            result.Text = speed is null ? "No deck answered. Is it plugged in?"
                : $"Your deck took {speed.PicturesPerSecond:0} pictures a second on all {speed.Keys} keys. "
                    + (speed.IsFull ? "That is enough for every animation." : "Animations take as long as planned, with fewer steps.");
            check.IsEnabled = _session.Live;
        };
        motion.Children.Add(check);
        motion.Children.Add(result);
    }

    /// <summary>Fields for a settings class. Changing <paramref name="reloadOn"/> builds the panel again, as other fields depend on it.</summary>
    private void AddForm<T>(StackPanel card, T current, Action<T> save, Func<SettingField, bool>? show = null, string? reloadOn = null) where T : class, new()
    {
        var fields = SettingsSchema.ForSettings(typeof(T));
        var editor = new SettingsEditor(fields, JsonSerializer.SerializeToElement(current, ProfileJson.Options));
        foreach (var field in fields.Where(f => show?.Invoke(f) != false))
        {
            var input = FieldEditor(editor, field, v =>
            {
                save(EditorSession.FromForm<T>(v));
                if (field.Key == reloadOn)
                    Avalonia.Threading.Dispatcher.UIThread.Post(Reload); // not from inside the selection event
            });
            card.Children.Add(input);
        }
    }
}
