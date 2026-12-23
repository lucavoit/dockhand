using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;

namespace Dockhand.Core.Configuration;

/// <summary>What a double or a long press of a control does, next to its normal press.</summary>
public sealed class ExtraPress
{
    /// <summary>Action id, as on a key. Empty if it opens a <see cref="Menu"/>.</summary>
    public string Action { get; set; } = "";

    public JsonElement? Settings { get; set; }

    /// <summary>The menu it opens instead of running an action.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Menu { get; set; }

    /// <summary>The name shown for a moment when it runs; empty = the action's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; set; }

    /// <summary>#rrggbb, for the same moment.</summary>
    [Color]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Color { get; set; }

    [Icon]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; set; }

    internal string Fingerprint => $"{Action}\u0002{Settings?.GetRawText()}\u0002{Menu}\u0002{Label}\u0002{Color}\u0002{Icon}";
}

/// <summary>Timing of double and long presses, and what the deck shows of them.</summary>
public sealed record PressSettings
{
    public const int MinDoubleMs = 200, MaxDoubleMs = 500, MinLongMs = 350, MaxLongMs = 1000;

    /// <summary>A second press this soon after the first makes a double press.</summary>
    public int DoubleMs { get; init; } = 300;

    /// <summary>Holding this long makes a long press.</summary>
    public int LongMs { get; init; } = 500;

    /// <summary>Small marks on keys that have more presses.</summary>
    public bool Marks { get; init; } = true;

    /// <summary>A frame fills while a key with a long press is held.</summary>
    public bool Progress { get; init; } = true;

    /// <summary>Shows for a moment what a double or long press ran.</summary>
    public bool ShowRan { get; init; } = true;

    [JsonIgnore]
    public int DoubleWindow => Math.Clamp(DoubleMs, MinDoubleMs, MaxDoubleMs);

    [JsonIgnore]
    public int LongHold => Math.Clamp(LongMs, MinLongMs, MaxLongMs);
}
