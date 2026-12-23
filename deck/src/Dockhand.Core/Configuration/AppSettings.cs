using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Dockhand.Core.Configuration;

/// <summary>profile.json <c>"popup"</c>: the on-screen deck for when the hardware isn't at hand.</summary>
public sealed class PopupSettings
{
    [Description("Shortcut that opens the on-screen deck from anywhere, e.g. Ctrl+Alt+D. Empty: no shortcut (the tray icon still opens it).")]
    public string? Hotkey { get; set; } = "Ctrl+Alt+D";

    [Description("Close the on-screen deck after a key is pressed.")]
    public bool CloseAfterPress { get; set; }

    [JsonIgnore]
    public bool IsDefault => Hotkey == "Ctrl+Alt+D" && !CloseAfterPress;
}

/// <summary>profile.json <c>"remote"</c>: the deck in a phone or browser on your home network.</summary>
public sealed class RemoteSettings
{
    [Description("Serve the deck to phones and browsers on your local network. Only someone with the secret link can use it.")]
    public bool Enabled { get; set; }

    [Description("Network port. Windows asks once whether to allow it.")]
    public int Port { get; set; } = 8765;

    [JsonIgnore]
    public bool IsDefault => !Enabled && Port == 8765;
}

/// <summary>profile.json <c>"connect"</c>: the local interface other apps use to add keys (see docs/CONNECT.md).</summary>
public sealed class ConnectSettings
{
    [Description("Let apps on this PC offer keys to Dockhand. Each new app still needs your OK.")]
    public bool Enabled { get; set; } = true;

    [Description("Port on this PC only (127.0.0.1); never reachable from the network.")]
    public int Port { get; set; } = 8766;

    [JsonIgnore]
    public bool IsDefault => Enabled && Port == 8766;
}

/// <summary>profile.json <c>"backup"</c>: a copy of the profile (and its images) after every change.</summary>
public sealed class BackupSettings
{
    [Description("Folder for backups, e.g. a OneDrive folder. Empty: no backups.")]
    public string? Folder { get; set; }

    [Description("How many backups to keep; older ones are deleted.")]
    public int Keep { get; set; } = 30;

    [JsonIgnore]
    public bool IsDefault => string.IsNullOrWhiteSpace(Folder) && Keep == 30;
}
