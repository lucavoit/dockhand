namespace Dockhand.Core.Actions;

/// <summary>Action ids from profile.json mapped to their classes.</summary>
public sealed class ActionRegistry
{
    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DeckActionRegistration> _all = [];

    public ActionRegistry(IEnumerable<DeckActionRegistration> registrations)
    {
        foreach (var r in registrations)
        {
            if (!typeof(DeckAction).IsAssignableFrom(r.ActionType))
                throw new InvalidOperationException($"{r.ActionType.Name} is not a DeckAction.");
            if (!_types.TryAdd(r.Id, r.ActionType))
                throw new InvalidOperationException($"Action id '{r.Id}' is registered twice.");
            _all.Add(r);
        }
    }

    public IReadOnlyCollection<string> Ids => _types.Keys;

    /// <summary>All registrations in the order they were added (the editor's action list).</summary>
    public IReadOnlyList<DeckActionRegistration> All => _all;

    public DeckActionRegistration? Get(string id) => _all.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    public Type? Find(string id) => _types.GetValueOrDefault(id);
}
