using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dockhand.Core.Connect;

/// <summary>
/// One action an app offers (see docs/CONNECT.md). Profiles refer to it as <c>app.{app}.{id}</c>;
/// its <see cref="Options"/> are the fields the editor shows for the key.
/// </summary>
public sealed class ConnectActionDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Group { get; set; }

    /// <summary>press (any control), knob (turns too) or screen (only shows something).</summary>
    public string Placement { get; set; } = "press";

    /// <summary>The app pushes this key's content (title, value, progress, ...).</summary>
    public bool Live { get; set; }

    public string? Icon { get; set; }

    /// <summary>
    /// Id of another action of the same app that is the default picture for keys with this action
    /// (usually a <c>screen</c> action). The person can change the action and the picture separately.
    /// </summary>
    public string? Display { get; set; }

    public List<ConnectOption> Options { get; set; } = [];
}

public sealed class ConnectOption
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";

    /// <summary>text, multiline, integer, number, toggle, choice, color, icon or list.</summary>
    public string Type { get; set; } = "text";

    public string? Help { get; set; }
    public JsonElement? Default { get; set; }
    public bool Required { get; set; }
    public int? MaxLength { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public int? MaxItems { get; set; }
    public List<ConnectChoice>? Choices { get; set; }

    /// <summary>Name of a list the app serves (<c>PUT /v1/apps/{app}/lists/{name}</c>) whose items are the choices.</summary>
    public string? ChoicesFrom { get; set; }
}

public sealed class ConnectChoice
{
    public string Value { get; set; } = "";
    public string? Label { get; set; }
    public string? Icon { get; set; }
}

/// <summary>What an app has pushed for a key. Every field is optional; only sent fields change.</summary>
public sealed class ConnectState
{
    public string? Title { get; set; }
    public string? Value { get; set; }
    public double? Progress { get; set; }
    public string? Icon { get; set; }
    public string? Color { get; set; }
    public string? Badge { get; set; }
    public bool? Busy { get; set; }
}

/// <summary>An app and what it offers, as saved for the editor (never contains the token).</summary>
public sealed class ConnectAppFile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Icon { get; set; }
    public string? Launch { get; set; }
    public List<ConnectActionDef> Actions { get; set; } = [];
    public Dictionary<string, List<ConnectChoice>> Lists { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>An allowed app as the settings window lists it.</summary>
public sealed record ConnectAppInfo(string App, string Name, bool Online, int Actions, int Keys);

public sealed class RegisterRequest
{
    public string App { get; set; } = "";
    public string? Name { get; set; }
    public string? Icon { get; set; }
    public string? Launch { get; set; }
    public string? Callback { get; set; }
}

/// <summary>Why a request was refused; becomes the HTTP status and an error body.</summary>
public sealed class ConnectException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public static class ConnectJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };
}
