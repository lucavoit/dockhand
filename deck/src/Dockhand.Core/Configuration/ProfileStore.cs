using Microsoft.Extensions.Logging;

namespace Dockhand.Core.Configuration;

/// <summary>Loads profile.json and reloads it live when the file is saved. A broken edit keeps the last good profile.</summary>
public sealed class ProfileStore : IDisposable
{
    private readonly ILogger<ProfileStore> _log;
    private readonly FileSystemWatcher? _watcher;
    private readonly Timer _debounce;

    public ProfileStore(DeckPaths paths, ILogger<ProfileStore> log)
    {
        _log = log;
        Path = paths.ProfilePath;
        Current = LoadOrDefault();
        _debounce = new Timer(_ => Reload());

        var dir = System.IO.Path.GetDirectoryName(Path)!;
        if (Directory.Exists(dir))
        {
            _watcher = new FileSystemWatcher(dir, System.IO.Path.GetFileName(Path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += (_, _) => _debounce.Change(300, Timeout.Infinite);
            _watcher.Created += (_, _) => _debounce.Change(300, Timeout.Infinite);
            _watcher.Renamed += (_, _) => _debounce.Change(300, Timeout.Infinite);
        }
    }

    public string Path { get; }

    public Profile Current { get; private set; }

    public event Action<Profile>? Changed;

    public void Reload()
    {
        try
        {
            var profile = ProfileJson.Parse(File.ReadAllText(Path));
            Current = profile;
            _log.LogInformation("Profile reloaded: {Pages} page(s)", profile.Pages.Count);
            Changed?.Invoke(profile);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            _log.LogWarning("Profile not applied, keeping the previous one: {Message}", ex.Message);
        }
    }

    private Profile LoadOrDefault()
    {
        try
        {
            if (File.Exists(Path))
                return ProfileJson.Parse(File.ReadAllText(Path));
            _log.LogWarning("No profile at {Path}; starting with an empty deck. See profile.example.json.", Path);
        }
        catch (Exception ex)
        {
            _log.LogError("Could not read {Path}: {Message}", Path, ex.Message);
        }
        return ProfileJson.Parse("{}");
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce.Dispose();
    }
}
