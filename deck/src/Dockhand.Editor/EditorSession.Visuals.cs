using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Control = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>Live states, day and night looks, album colors and animations.</summary>
public sealed partial class EditorSession
{
    public VisualSettings Visuals => Document.Profile.Visuals ?? new VisualSettings();

    /// <summary>Changes the visuals block; one that says nothing new is left out of the profile.</summary>
    internal void SetVisuals(Action<VisualSettings> change)
    {
        Document.Edit(p =>
        {
            var visuals = p.Visuals ?? new VisualSettings();
            change(visuals);
            if (Same(visuals.Theme, new ThemeSettings()))
                visuals.Theme = null;
            if (Same(visuals.Album, new AlbumSettings()))
                visuals.Album = null;
            if (Same(visuals.Motion, new MotionSettings()))
                visuals.Motion = null;
            if (Same(visuals.Holidays, new HolidaySettings()))
                visuals.Holidays = null;
            p.Visuals = visuals.IsDefault ? null : visuals;
        }, "visuals");
        Changed?.Invoke();
    }

    private static bool Same<T>(T? a, T b) where T : class =>
        a is null || JsonSerializer.Serialize(a, ProfileJson.Options) == JsonSerializer.Serialize(b, ProfileJson.Options);

    internal static T FromForm<T>(JsonElement? values) where T : class, new() =>
        values is { ValueKind: JsonValueKind.Object } v ? v.Deserialize<T>(ProfileJson.Options) ?? new T() : new T();

    /// <summary>The states a key can show: those of its own picture, if it has one, or else of its action.</summary>
    internal IReadOnlyList<LiveStateAttribute> StatesOf(Slot slot) =>
        LiveStateAttribute.Of(Catalog.Registry.Find(Catalog.Registry.DisplayOf(slot)?.Action ?? slot.Action));

    /// <summary>Sets how a key shows one state; empty values bring the usual look back.</summary>
    internal void SetLive(Control control, string state, JsonElement? values)
    {
        if (SlotOf(control) is not { } slot)
            return;
        var before = LiveLook.KeyOf(slot.Live);
        var looks = new Dictionary<string, LiveLook>(slot.Live ?? []);
        var look = FromForm<LiveLook>(values);
        if (look.IsEmpty)
            looks.Remove(state);
        else
            looks[state] = look;
        if (LiveLook.KeyOf(looks) == before)
            return;
        slot.Live = looks.Count == 0 ? null : looks;
        Document.Set(Page, control, slot, $"live {Page} {control} {state}");
        Changed?.Invoke();
    }

    /// <summary>Has the deck show a moving test picture for a few seconds and counts. Null if there is none.</summary>
    internal async Task<DeckSpeed?> MeasureSpeedAsync() => (await _client.SendAsync(new DeckRequest("speed")))?.Speed;
}
