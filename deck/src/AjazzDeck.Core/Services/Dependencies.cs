using System.Reflection;

namespace AjazzDeck.Core.Services;

/// <summary>Reads what a service or action depends on from its constructor.</summary>
public static class Dependencies
{
    /// <summary>The <see cref="DeckService"/> types taken by the widest public constructor (the one DI picks).</summary>
    public static IReadOnlyList<Type> ServiceTypes(Type type)
    {
        var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
        return ctor is null
            ? []
            : ctor.GetParameters().Select(p => p.ParameterType)
                .Where(t => typeof(DeckService).IsAssignableFrom(t))
                .Distinct()
                .ToList();
    }
}
