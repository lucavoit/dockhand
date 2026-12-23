using System.ComponentModel;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;

namespace Dockhand.Core.Configuration;

/// <summary>profile.json <c>"popup"</c>: the on-screen deck for when the hardware isn't at hand.</summary>
public sealed class PopupSettings
{
    [Description("Opens the on-screen deck from anywhere. Without one, the tray icon still opens it.")]
    [Format(SettingFormat.Shortcut)]
    public string? Hotkey { get; set; } = "Ctrl+Alt+D";

    [Description("Close the on-screen deck after a key is pressed.")]
    public bool CloseAfterPress { get; set; }

    [JsonIgnore]
    public bool IsDefault => Hotkey == "Ctrl+Alt+D" && !CloseAfterPress;
}

/// <summary>profile.json <c>"remote"</c>: the deck in a phone or browser on your home network.</summary>
public sealed class RemoteSettings
{
    [Description("Lets phones and browsers on your home network use the deck. They need the secret link.")]
    public bool Enabled { get; set; }

    [Description("Only change this if another program uses the same number. Windows asks once whether to allow it.")]
    [Advanced]
    public int Port { get; set; } = 8765;

    [JsonIgnore]
    public bool IsDefault => !Enabled && Port == 8765;
}

/// <summary>profile.json <c>"connect"</c>: the local interface other apps use to add keys (see docs/CONNECT.md).</summary>
public sealed class ConnectSettings
{
    [Description("Let apps on this PC offer keys to Dockhand. Each new app still needs your OK.")]
    public bool Enabled { get; set; } = true;

    [Description("Only change this if another program uses the same number. Other PCs can't reach it.")]
    [Advanced]
    public int Port { get; set; } = 8766;

    [JsonIgnore]
    public bool IsDefault => Enabled && Port == 8766;
}

/// <summary>profile.json <c>"backup"</c>: a copy of the profile (and its images) after every change.</summary>
public sealed class BackupSettings
{
    [Description("Without a folder there are no backups. A OneDrive folder keeps them off this PC too.")]
    [Format(SettingFormat.Folder)]
    public string? Folder { get; set; }

    [DisplayName("Backups to keep")]
    [Description("Older ones are deleted.")]
    public int Keep { get; set; } = 30;

    [JsonIgnore]
    public bool IsDefault => string.IsNullOrWhiteSpace(Folder) && Keep == 30;
}
