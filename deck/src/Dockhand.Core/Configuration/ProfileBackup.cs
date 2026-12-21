using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Core.Configuration;

/// <summary>
/// Writes a <c>.dockhand</c> archive into the profile's backup folder (e.g. OneDrive) a few
/// seconds after each change, skips copies identical to the newest one, and keeps the newest
/// <see cref="BackupSettings.Keep"/>.
/// </summary>
public sealed class ProfileBackup(ProfileStore profiles, ILogger<ProfileBackup> log) : IHostedService, IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);
    private Timer? _timer;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = new Timer(_ => Run(), null, Timeout.Infinite, Timeout.Infinite);
        profiles.Changed += OnChanged;
        OnChanged(profiles.Current); // one at start, so a fresh folder gets a copy
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        profiles.Changed -= OnChanged;
        return Task.CompletedTask;
    }

    private void OnChanged(Profile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.Backup?.Folder))
            _timer?.Change(Delay, Timeout.InfiniteTimeSpan);
    }

    private void Run()
    {
        if (profiles.Current.Backup is not { Folder: { Length: > 0 } folder } settings)
            return;
        try
        {
            var written = BackUp(profiles.Path, folder, settings.Keep, DateTime.Now);
            if (written is not null)
                log.LogInformation("Profile backed up to {Path}", written);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            log.LogWarning("Backup to {Folder} failed: {Message}", folder, ex.Message);
        }
    }

    /// <summary>Returns the new file, or null when it would equal the newest backup.</summary>
    public static string? BackUp(string profilePath, string folder, int keep, DateTime now)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"profile-{now:yyyyMMdd-HHmmss}{ProfileArchive.Extension}");
        ProfileArchive.Export(File.ReadAllText(profilePath), path);
        var backups = Directory.GetFiles(folder, "profile-*" + ProfileArchive.Extension).Order(StringComparer.Ordinal).ToList();
        var previous = backups.Where(b => !string.Equals(b, path, StringComparison.OrdinalIgnoreCase)).LastOrDefault();
        if (previous is not null && ProfileArchive.Fingerprint(previous) == ProfileArchive.Fingerprint(path))
        {
            File.Delete(path);
            return null;
        }
        foreach (var old in backups.Take(Math.Max(0, backups.Count - Math.Max(1, keep))))
            File.Delete(old);
        return path;
    }

    public void Dispose() => _timer?.Dispose();
}
