using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Actions.ShareNot;

public enum RecordState { Idle, Recording, Saving }

/// <summary>A running program: its id, its parent's id and its file name.</summary>
internal sealed record RunningProgram(int Id, int Parent, string Name);

/// <summary>The newest file ShareNot saved. <paramref name="Picture"/> is null for videos.</summary>
public sealed record Capture(string Path, DateTime Taken, SKImage? Picture)
{
    public bool IsVideo => ShareNotClient.IsVideo(Path);
}

/// <summary>
/// Talks to ShareNot (github.com/Cosebdd/ShareNot), the ShareX without uploads. Commands go through its
/// own command line, which hands them to the running program. It reports nothing back, so the rest is
/// observed: a recording from the ffmpeg it runs, captures from the folder it saves to, and workflows
/// from its settings file.
/// </summary>
public sealed class ShareNotClient : IDisposable
{
    private const string Program = "ShareNot.exe", Encoder = "ffmpeg.exe";
    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];
    private static readonly string[] Videos = [".mp4", ".mkv", ".webm", ".mov", ".avi"];

    /// <summary>A GIF is encoded in a second run, which starts right after the recording.</summary>
    private static readonly TimeSpan EncodeGap = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly string _knownPath;
    private int _watchers;
    private Timer? _timer;
    private FileSystemWatcher? _files;
    private string? _watched;
    private DateTime _nextFolderCheck;
    private int _recorder;
    private DateTime _recordedUntil, _checked;
    private bool _ticking;

    public ShareNotClient(DeckPaths paths) => _knownPath = Path.Combine(paths.DataDirectory, "sharenot.path");

    // Replaced by tests.
    internal Func<IReadOnlyList<RunningProgram>> Running { get; set; } = RunningPrograms;
    internal Func<int, string?> PathOf { get; set; } = ProgramPath;
    internal Action<string, IReadOnlyList<string>> Launch { get; set; } = Start;
    internal string Documents { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    internal IReadOnlyList<string> InstallFolders { get; set; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ShareNot"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "ShareNot"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ShareNot"),
    ];

    /// <summary>The recording started or ended, or there is a new capture. Raised on any thread.</summary>
    public event Action? Changed;

    public RecordState State { get; private set; }

    /// <summary>When the recording started (UTC).</summary>
    public DateTime StartedAt { get; private set; }

    public Capture? Latest { get; private set; }

    // ---- commands ----

    /// <summary>The program: the running one, one that ran before, or the installed one. Null = not on this PC.</summary>
    public string? FindProgram()
    {
        foreach (var program in Running().Where(p => Is(p, Program)))
        {
            if (PathOf(program.Id) is not { } path)
                continue;
            Remember(path); // a portable copy is found again when it isn't running
            return path;
        }
        return Known() ?? InstallFolders.Select(f => Path.Combine(f, Program)).FirstOrDefault(File.Exists);
    }

    public bool IsInstalled => FindProgram() is not null;

    /// <summary>Runs a command, e.g. "RectangleRegion", or "OCR" with a file. Starts ShareNot in the tray if needed.</summary>
    public void Run(string command, string? value = null)
    {
        var program = FindProgram() ?? throw new InvalidOperationException("ShareNot was not found on this PC");
        // "silent" keeps the main window closed on a cold start; a running ShareNot ignores it.
        Launch(program, value is null ? ["-" + command, "-silent"] : ["-" + command, value, "-silent"]);
    }

    /// <summary>Starts a recording, or stops the one that runs.</summary>
    public void Record(string command)
    {
        CheckRecording();
        // While it saves, a start would be ignored or begin a new recording nobody asked for.
        Run(State == RecordState.Idle ? command : "StopScreenRecording");
    }

    // ---- what is going on ----

    /// <summary>Keeps <see cref="State"/> and <see cref="Latest"/> up to date until the result is disposed.</summary>
    public IDisposable Watch()
    {
        lock (_gate)
        {
            if (++_watchers == 1)
            {
                _nextFolderCheck = default;
                _timer = new Timer(_ => Tick(), null, 0, 500);
            }
        }
        return new Watcher(this);
    }

    private sealed class Watcher(ShareNotClient owner) : IDisposable
    {
        private ShareNotClient? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is not { } client)
                return;
            lock (client._gate)
            {
                if (--client._watchers == 0)
                    client.StopLocked();
            }
        }
    }

    private void StopLocked()
    {
        _timer?.Dispose();
        _timer = null;
        _files?.Dispose();
        _files = null;
        _watched = null;
    }

    public void Dispose()
    {
        lock (_gate)
            StopLocked();
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_ticking || _timer is null)
                return;
            _ticking = true;
        }
        try
        {
            CheckRecording();
            if (DateTime.UtcNow >= _nextFolderCheck)
            {
                _nextFolderCheck = DateTime.UtcNow.AddSeconds(10); // the folder can change or appear later
                WatchFolder();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or ArgumentException)
        {
            // Tried again on the next tick.
        }
        finally
        {
            lock (_gate)
                _ticking = false;
        }
    }

    internal void CheckRecording() => CheckRecording(DateTime.UtcNow);

    /// <summary>
    /// ShareNot records with an ffmpeg of its own: while that one runs, it records. A GIF gets a second
    /// ffmpeg afterwards; that is saving. A pause ends ffmpeg as well and looks like the end.
    /// </summary>
    internal void CheckRecording(DateTime now)
    {
        var programs = Running();
        var owners = programs.Where(p => Is(p, Program)).Select(p => p.Id).ToHashSet();
        var encoders = programs.Where(p => Is(p, Encoder) && owners.Contains(p.Parent)).Select(p => p.Id).ToList();
        lock (_gate)
        {
            var before = State;
            // Nobody looked for a while: what was known then says nothing about what runs now.
            if (now - _checked > EncodeGap)
                State = RecordState.Idle;
            _checked = now;
            var known = State;
            if (encoders.Count == 0)
            {
                if (known == RecordState.Recording)
                    _recordedUntil = now;
                State = RecordState.Idle;
            }
            else if (known == RecordState.Recording && !encoders.Contains(_recorder)
                || known == RecordState.Idle && now - _recordedUntil < EncodeGap)
            {
                State = RecordState.Saving;
            }
            else if (known == RecordState.Idle)
            {
                State = RecordState.Recording;
                _recorder = encoders[0];
                StartedAt = StartOf(_recorder) ?? now;
            }
            if (State == before)
                return;
        }
        Changed?.Invoke();
    }

    // ---- its files ----

    /// <summary>Where ShareNot keeps its settings, and its captures unless told otherwise.</summary>
    internal string PersonalFolder()
    {
        var folder = Path.Combine(Documents, "ShareNot");
        var beside = FindProgram() is { } program ? Path.GetDirectoryName(program) : null;
        if (beside is not null && File.Exists(Path.Combine(beside, "Portable")))
            return Path.Combine(beside, "ShareNot");
        foreach (var config in new[] { beside, folder }.OfType<string>().Select(f => Path.Combine(f, "PersonalPath.cfg")))
        {
            if (File.Exists(config) && File.ReadAllText(config).Trim() is { Length: > 0 } path)
                return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path), beside ?? folder);
        }
        return folder;
    }

    internal string CaptureFolder()
    {
        var personal = PersonalFolder();
        if (Read(Path.Combine(personal, "ApplicationConfig.json")) is { } json)
        {
            using (json)
            {
                var root = json.RootElement;
                if (root.TryGetProperty("UseCustomScreenshotsPath", out var custom) && custom.ValueKind == JsonValueKind.True)
                {
                    var paths = new[] { "CustomScreenshotsPath", "CustomScreenshotsPath2" }
                        .Select(n => root.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null)
                        .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Environment.ExpandEnvironmentVariables(p!)).ToList();
                    if ((paths.FirstOrDefault(Directory.Exists) ?? paths.FirstOrDefault()) is { } path)
                        return path;
                }
            }
        }
        return Path.Combine(personal, "Screenshots");
    }

    /// <summary>The workflows with a name of their own; ShareNot finds them by it.</summary>
    public IReadOnlyList<string> Workflows()
    {
        try
        {
            using var json = Read(Path.Combine(PersonalFolder(), "HotkeysConfig.json"));
            if (json is null || !json.RootElement.TryGetProperty("Hotkeys", out var hotkeys) || hotkeys.ValueKind != JsonValueKind.Array)
                return [];
            return [.. hotkeys.EnumerateArray()
                .Select(h => h.ValueKind == JsonValueKind.Object && h.TryGetProperty("TaskSettings", out var t) && t.ValueKind == JsonValueKind.Object
                    && t.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "")
                .Where(n => n.Length > 0 && n[0] != '-').Distinct()];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static JsonDocument? Read(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonDocument.Parse(stream);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null; // being written right now
        }
    }

    private void WatchFolder()
    {
        var folder = CaptureFolder();
        lock (_gate)
        {
            if (_timer is null || (folder == _watched && Directory.Exists(folder)))
                return;
            _files?.Dispose();
            _files = null;
            _watched = null;
            if (!Directory.Exists(folder))
                return;
            var files = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            files.Created += (_, e) => Offer(e.FullPath);
            files.Changed += (_, e) => Offer(e.FullPath);
            files.Renamed += (_, e) => Offer(e.FullPath);
            files.Error += (_, _) => { lock (_gate) _watched = null; };
            files.EnableRaisingEvents = true;
            (_files, _watched) = (files, folder);
        }
        if (Newest(folder) is { } newest)
            Offer(newest);
    }

    /// <summary>The newest capture. ShareNot sorts them into a folder a month, so only the newest folder is read.</summary>
    internal static string? Newest(string folder)
    {
        var root = new DirectoryInfo(folder);
        return root.EnumerateDirectories("*", SearchOption.AllDirectories).Prepend(root).OrderByDescending(d => d.LastWriteTimeUtc)
            .Select(d => d.EnumerateFiles().Where(f => IsCapture(f.FullName)).MaxBy(f => f.LastWriteTimeUtc)?.FullName)
            .FirstOrDefault(f => f is not null);
    }

    internal static bool IsVideo(string path) => Videos.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Leaves out the pieces of a recording that ShareNot joins later.</summary>
    internal static bool IsCapture(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return (Pictures.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || IsVideo(path))
            && !name.EndsWith("-temp", StringComparison.Ordinal) && !name.EndsWith("-concat", StringComparison.Ordinal);
    }

    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);

    private void Offer(string path)
    {
        if (!IsCapture(path))
            return;
        lock (_loading)
        {
            if (!_loading.Add(path))
                return; // several events come for one file
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await LoadAsync(path);
            }
            finally
            {
                lock (_loading)
                    _loading.Remove(path);
            }
        });
    }

    /// <summary>Waits until the file is written; a long recording is being written the whole time.</summary>
    internal async Task LoadAsync(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                    return;
                byte[] data = [];
                await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length > 0 && !IsVideo(path))
                    {
                        data = new byte[stream.Length];
                        await stream.ReadExactlyAsync(data);
                    }
                    else if (stream.Length == 0)
                        throw new IOException("Still empty");
                }
                var picture = data.Length == 0 ? null : Media.CoverArt.Decode(data, "");
                if (picture is null && !IsVideo(path))
                    throw new IOException("Not complete yet");
                var taken = File.GetLastWriteTime(path);
                lock (_gate)
                {
                    if (Latest is { } now && now.Path != path && now.Taken > taken && File.Exists(now.Path))
                        return;
                    Latest = new Capture(path, taken, picture); // the old picture may still be drawn, so the GC frees it
                }
                Changed?.Invoke();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                    return; // the end of a longer recording raises an event of its own
                await Task.Delay(250);
            }
        }
    }

    /// <summary>The newest capture, looked up now if nothing watches. Null = there is none.</summary>
    public string? LatestPath()
    {
        lock (_gate)
        {
            if (_watchers > 0 && Latest is { } latest && File.Exists(latest.Path))
                return latest.Path;
        }
        var folder = CaptureFolder();
        return Directory.Exists(folder) ? Newest(folder) : null;
    }

    // ---- Windows ----

    private static bool Is(RunningProgram program, string name) => string.Equals(program.Name, name, StringComparison.OrdinalIgnoreCase);

    private string? Known()
    {
        try
        {
            // Only ever a ShareNot.exe, whatever the file says.
            return File.Exists(_knownPath) && File.ReadAllText(_knownPath).Trim() is { Length: > 0 } path
                && string.Equals(Path.GetFileName(path), Program, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Remember(string path)
    {
        try
        {
            if (Known() == path)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(_knownPath)!);
            File.WriteAllText(_knownPath, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It is found again while it runs.
        }
    }

    private static void Start(string program, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program) };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var _ = Process.Start(info);
    }

    private static string? ProgramPath(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null; // gone, or run as administrator
        }
    }

    private static DateTime? StartOf(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>One snapshot of all programs with their parents, which <see cref="Process"/> doesn't tell.</summary>
    private static IReadOnlyList<RunningProgram> RunningPrograms()
    {
        if (!OperatingSystem.IsWindows())
            return [];
        var snapshot = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot == -1)
            return [];
        try
        {
            var all = new List<RunningProgram>();
            var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                all.Add(new RunningProgram(entry.Id, entry.ParentId, entry.File));
            return all;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public int Size, Usage, Id;
        public nint Heap;
        public int Module, Threads, ParentId, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    [DllImport("kernel32.dll")] private static extern nint CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
