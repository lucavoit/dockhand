using Dockhand.Core.Connect;

namespace Dockhand.Core.Actions;

/// <summary>
/// Action ids from profile.json mapped to their classes: the built-in ones fixed at start-up, and
/// the ones connected apps offer, which come and go while Dockhand runs.
/// </summary>
public sealed class ActionRegistry
{
    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DeckActionRegistration> _builtIn = [];
    private readonly IExternalActionSource? _external;

    public ActionRegistry(IEnumerable<DeckActionRegistration> registrations, IExternalActionSource? external = null)
    {
        _external = external;
        if (external is not null)
            external.Changed += () => Changed?.Invoke();
        foreach (var r in registrations)
        {
            if (!typeof(DeckAction).IsAssignableFrom(r.ActionType))
                throw new InvalidOperationException($"{r.ActionType.Name} is not a DeckAction.");
            if (!_types.TryAdd(r.Id, r.ActionType))
                throw new InvalidOperationException($"Action id '{r.Id}' is registered twice.");
            _builtIn.Add(r);
        }
    }

    /// <summary>Connected apps added or removed actions.</summary>
    public event Action? Changed;

    public IReadOnlyCollection<string> Ids => All.Select(r => r.Id).ToList();

    /// <summary>All registrations in the order they were added, then the connected apps' (the editor's action list).</summary>
    public IReadOnlyList<DeckActionRegistration> All =>
        _external is { Actions: { Count: > 0 } extra } ? [.. _builtIn, .. extra] : _builtIn;

    public DeckActionRegistration? Get(string id) =>
        _builtIn.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? _external?.Actions.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What a key shows when it is not its action's own picture: the key's own choice, or else the
    /// default an app gave its action. Settings the picture has none of come from the key, so options
    /// with the same name (e.g. a project) are shared. Null = the action draws itself.
    /// </summary>
    public Configuration.SlotDisplay? DisplayOf(Configuration.Slot slot)
    {
        if (slot.Display is { } chosen)
            return chosen.Action.Length == 0 ? null : new Configuration.SlotDisplay { Action = chosen.Action, Settings = chosen.Settings ?? slot.Settings };
        return Get(slot.Action) is { AppId: { } app, External.Display: { Length: > 0 } preset }
            ? new Configuration.SlotDisplay { Action = ConnectCatalog.ActionId(app, preset), Settings = slot.Settings }
            : null;
    }

    public Type? Find(string id) => _types.GetValueOrDefault(id) ?? (Get(id) is { AppId: not null } r ? r.ActionType : null);
}
