using System.Text.Json;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dockhand.Actions.Popups;

/// <summary>Entries from the profile. Choosing one does what a key with that action does when pressed.</summary>
public sealed class OwnMenu(ActionRegistry registry, IServiceProvider services) : ChoiceMenu
{
    private List<Choice>? _choices;

    protected override string EmptyText => "This menu has no entries yet";

    protected override IReadOnlyList<Choice> Choices => _choices ??= [.. Entries.Select(e => ToChoice(e, registry, services))];

    protected override Func<Task>? Take(int index)
    {
        var (entry, name) = (Entries[index], Choices[index].Name);
        return () => Press(entry, name);
    }

    private static Choice ToChoice(Slot entry, ActionRegistry registry, IServiceProvider services)
    {
        var (face, kind) = FaceOf(entry, registry, services);
        return new Choice(face.Label, face.Color, () => string.Equals(kind, face.Label, StringComparison.OrdinalIgnoreCase) ? "" : kind, face.Icon);
    }

    /// <summary>An entry's name, colour and icon, and the name of its action.</summary>
    public static (ActionFace Face, string Kind) FaceOf(Slot entry, ActionRegistry registry, IServiceProvider services)
    {
        var kind = registry.Get(entry.Action)?.DisplayName ?? entry.Action;
        ActionFace? face = null;
        if (registry.Find(entry.Action) is { } type)
        {
            try
            {
                var action = (DeckAction)ActivatorUtilities.CreateInstance(services, type);
                action.Setup(entry.Title, entry.Settings);
                if (action is Dockhand.Core.Connect.ExternalAction external)
                    external.Bind(entry.Action, registry.Get(entry.Action));
                face = action.Face;
            }
            catch (JsonException)
            {
                // Settings broken by hand: the name still shows, and choosing it tells what is wrong.
            }
        }
        var label = entry.Settings is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
        if (string.IsNullOrWhiteSpace(face?.Label))
            face = new ActionFace(entry.Title ?? (string.IsNullOrWhiteSpace(label) ? kind : label), face?.Color ?? Theme.Accent, face?.Icon);
        return (face, kind);
    }
}
