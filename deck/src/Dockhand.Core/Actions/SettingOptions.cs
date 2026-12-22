using System.Text.Json.Nodes;

namespace Dockhand.Core.Actions;

/// <summary>One entry of a dropdown whose choices come from an account. Picking it writes <paramref name="Values"/>.</summary>
public sealed record SettingOption(string Name, string? Color, IReadOnlyDictionary<string, JsonNode?> Values);

/// <summary>
/// Loads the choices for a setting marked with <see cref="OptionsFromAttribute"/>, e.g. Toggl
/// projects. The editor calls it, never the running deck. Register it as a singleton.
/// </summary>
public interface ISettingOptions
{
    /// <summary>Setting keys an option fills in. The first one identifies the option.</summary>
    IReadOnlyList<string> Keys { get; }

    /// <summary>The setting that holds the picked option's name, so it can be shown before the list has loaded.</summary>
    string NameKey { get; }

    /// <summary>The setting that holds its colour, or null.</summary>
    string? ColorKey { get; }

    /// <summary>The entry for picking nothing.</summary>
    string NoneLabel { get; }

    /// <summary>What the account needs, e.g. "Toggl API token".</summary>
    string TokenLabel { get; }

    string TokenHelp { get; }

    bool Connected { get; }

    /// <summary>Checks the token against the account and keeps it only if it works.</summary>
    Task ConnectAsync(string token, CancellationToken ct = default);

    /// <summary>The choices, from memory after the first call unless <paramref name="refresh"/> is set.</summary>
    Task<IReadOnlyList<SettingOption>> LoadAsync(bool refresh = false, CancellationToken ct = default);
}

/// <summary>The editor shows a dropdown with the choices from an <see cref="ISettingOptions"/>.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class OptionsFromAttribute(Type source) : Attribute
{
    public Type Source { get; } = source;
}

/// <summary>A setting the editor fills in by itself (see <see cref="ISettingOptions"/>) and doesn't show.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HiddenSettingAttribute : Attribute;
