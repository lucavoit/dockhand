namespace AjazzDeck.Core.Configuration;

/// <summary>Where things live. Config roams (%APPDATA%), caches and logs stay local (%LOCALAPPDATA%).</summary>
public sealed class DeckPaths
{
    public DeckPaths(string? profileOverride = null, string? dataOverride = null)
    {
        ConfigDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AjazzDeck");
        DataDirectory = dataOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AjazzDeck");
        ProfilePath = profileOverride ?? Path.Combine(ConfigDirectory, "profile.json");
    }

    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public string ProfilePath { get; }
    public string FramesDirectory => Path.Combine(DataDirectory, "frames");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
}
