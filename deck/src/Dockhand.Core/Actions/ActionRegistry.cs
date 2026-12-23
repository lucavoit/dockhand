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

    public Type? Find(string id) => _types.GetValueOrDefault(id) ?? (Get(id) is { AppId: not null } r ? r.ActionType : null);
}
