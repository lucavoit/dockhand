using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace Dockhand.Core.Actions;

/// <summary>Name, colour and icon of an action where it isn't a key: in a menu, or as a double or long press.</summary>
public static class ActionFaces
{
    /// <summary>The face of an action with these settings, and the name of the action itself.</summary>
    public static (ActionFace Face, string Kind) Of(string id, string? title, JsonElement? settings, ActionRegistry registry, IServiceProvider services)
    {
        var kind = registry.Get(id)?.DisplayName ?? id;
        ActionFace? face = null;
        if (registry.Find(id) is { } type)
        {
            try
            {
                var action = (DeckAction)ActivatorUtilities.CreateInstance(services, type);
                action.Setup(title, settings);
                if (action is Connect.ExternalAction external)
                    external.Bind(id, registry.Get(id));
                face = action.Face;
            }
            catch (JsonException)
            {
                // Settings broken by hand: the name still shows, and running it tells what is wrong.
            }
        }
        var label = settings is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
        if (string.IsNullOrWhiteSpace(face?.Label))
            face = new ActionFace(title ?? (string.IsNullOrWhiteSpace(label) ? kind : label), face?.Color ?? Theme.Accent, face?.Icon);
        return (face, kind);
    }

    /// <summary>A double or long press: its own name, color and icon win over the action's.</summary>
    public static (ActionFace Face, string Kind) Of(ExtraPress press, Profile? profile, ActionRegistry registry, IServiceProvider services)
    {
        ActionFace face;
        string kind;
        if (press.Menu is { } name)
        {
            var menu = profile?.FindMenu(name);
            var registration = services.GetServices<PopupMenuRegistration>().FirstOrDefault(k => string.Equals(k.Id, menu?.Show, StringComparison.OrdinalIgnoreCase));
            var color = registration?.AccentOf(menu) ?? Theme.Accent;
            (face, kind) = (new ActionFace(name, color, IconOf(menu?.Icon is { Length: > 0 } own ? own : registration?.Icon ?? "list", color)), "Opens a menu");
        }
        else
            (face, kind) = Of(press.Action, null, press.Settings, registry, services);
        var tint = string.IsNullOrEmpty(press.Color) ? face.Color : KeyCanvas.Color(press.Color);
        return (new ActionFace(string.IsNullOrWhiteSpace(press.Label) ? face.Label : press.Label, tint,
            string.IsNullOrEmpty(press.Icon) ? face.Icon : IconOf(press.Icon, tint)), kind);
    }

    /// <summary>Draws a built-in icon in this color, or an image file as it is.</summary>
    public static Action<KeyCanvas, float, float, float> IconOf(string icon, SkiaSharp.SKColor color) => (canvas, x, y, size) =>
    {
        if (IconLibrary.Contains(icon))
            canvas.Icon(icon, x, y, size, canvas.IconColor(color));
        else if (AnimatedImage.Load(icon)?.FrameAt(TimeSpan.Zero) is { } image)
            canvas.Image(image, x - size / 2, y - size / 2, size);
    };
}
