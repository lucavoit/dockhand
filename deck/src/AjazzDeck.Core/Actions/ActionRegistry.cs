namespace AjazzDeck.Core.Actions;

public sealed record DeckActionRegistration(string Id, Type ActionType);

/// <summary>Action ids from profile.json mapped to their classes.</summary>
public sealed class ActionRegistry
{
    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);

    public ActionRegistry(IEnumerable<DeckActionRegistration> registrations)
    {
        foreach (var r in registrations)
        {
            if (!typeof(DeckAction).IsAssignableFrom(r.ActionType))
                throw new InvalidOperationException($"{r.ActionType.Name} is not a DeckAction.");
            if (!_types.TryAdd(r.Id, r.ActionType))
                throw new InvalidOperationException($"Action id '{r.Id}' is registered twice.");
        }
    }

    public IReadOnlyCollection<string> Ids => _types.Keys;

    public Type? Find(string id) => _types.GetValueOrDefault(id);
}
