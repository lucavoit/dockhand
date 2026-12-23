using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;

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
    public static (ActionFace Face, string Kind) FaceOf(Slot entry, ActionRegistry registry, IServiceProvider services) =>
        ActionFaces.Of(entry.Action, entry.Title, entry.Settings, registry, services);
}
