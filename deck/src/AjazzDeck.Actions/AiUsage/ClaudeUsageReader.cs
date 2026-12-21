using System.Text.Json;

namespace AjazzDeck.Actions.AiUsage;

public sealed record UsageWindow(long Used, long AutoLimit, DateTimeOffset? ResetsAt);

public sealed record ClaudeUsage(UsageWindow Block, UsageWindow Today, UsageWindow Week);

/// <summary>
/// Token usage from Claude Code transcripts (~/.claude/projects/**/*.jsonl), ported from
/// plugins/ai-usage/helper/usage-server.js. Cache reads are excluded; 5-hour windows are built
/// the way ccusage does. Files are re-parsed only when their size or timestamp changed.
/// </summary>
public sealed class ClaudeUsageReader
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Block = TimeSpan.FromHours(5);
    private const int HistoryDays = 30;

    private readonly Dictionary<string, (string Signature, List<Entry> Entries)> _fileCache = new();
    private readonly Func<DateTimeOffset> _now;

    public ClaudeUsageReader(IEnumerable<string>? roots = null, Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.Now);
        ProjectDirectories = (roots ?? DefaultRoots())
            .Select(r => Path.Combine(r.Trim(), "projects"))
            .ToList();
    }

    public IReadOnlyList<string> ProjectDirectories { get; }

    public IEnumerable<string> ExistingDirectories => ProjectDirectories.Where(Directory.Exists);

    public static IEnumerable<string> DefaultRoots()
    {
        if (Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } env)
            return env.Split(',');
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return [Path.Combine(home, ".claude"), Path.Combine(home, ".config", "claude")];
    }

    internal readonly record struct Entry(DateTimeOffset Time, long Tokens, string Id);

    public ClaudeUsage Read()
    {
        var dirs = ExistingDirectories.ToList();
        if (dirs.Count == 0)
            throw new InvalidOperationException("No Claude Code data found");

        var now = _now();
        var entries = LoadEntries(dirs, now);
        var blocks = BuildBlocks(entries);
        var last = blocks.Count > 0 ? blocks[^1] : null;
        var active = last is not null && now < last.End ? last : null;
        var maxBlock = blocks.Count == 0 ? 0 : blocks.Max(b => b.Tokens);

        var startOfDay = new DateTimeOffset(now.Date, now.Offset);
        long Sum(DateTimeOffset since) => entries.Where(e => e.Time >= since).Sum(e => e.Tokens);
        var today = Sum(startOfDay);
        var week = Sum(now - TimeSpan.FromDays(7));
        var maxDay = entries.GroupBy(e => e.Time.ToLocalTime().Date).Select(g => g.Sum(e => e.Tokens)).DefaultIfEmpty(0).Max();

        return new ClaudeUsage(
            new UsageWindow(active?.Tokens ?? 0, maxBlock, active?.End),
            new UsageWindow(today, maxDay, startOfDay + TimeSpan.FromDays(1)),
            new UsageWindow(week, Math.Max(maxBlock * 4, week), null));
    }

    internal sealed class UsageBlock(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;
        public DateTimeOffset End => Start + Block;
        public DateTimeOffset Last { get; set; } = start;
        public long Tokens { get; set; }
    }

    /// <summary>A window starts at the hour of its first message and lasts five hours; a 5 h gap also starts a new one.</summary>
    internal static List<UsageBlock> BuildBlocks(IEnumerable<Entry> sorted)
    {
        var blocks = new List<UsageBlock>();
        UsageBlock? current = null;
        foreach (var e in sorted)
        {
            if (current is null || e.Time >= current.End || e.Time - current.Last >= Block)
            {
                var start = new DateTimeOffset(e.Time.UtcTicks - e.Time.UtcTicks % Hour.Ticks, TimeSpan.Zero);
                current = new UsageBlock(start);
                blocks.Add(current);
            }
            current.Tokens += e.Tokens;
            current.Last = e.Time;
        }
        return blocks;
    }

    private List<Entry> LoadEntries(List<string> dirs, DateTimeOffset now)
    {
        var cutoff = now - TimeSpan.FromDays(HistoryDays);
        var seen = new HashSet<string>();
        var all = new List<Entry>();
        foreach (var dir in dirs)
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.AllDirectories))
            {
                var info = new FileInfo(file);
                if (info.LastWriteTimeUtc < cutoff.UtcDateTime)
                    continue;
                foreach (var e in ParseFile(info))
                {
                    if (e.Time < cutoff)
                        continue;
                    if (e.Id != ":" && !seen.Add(e.Id))
                        continue; // streamed messages repeat
                    all.Add(e);
                }
            }
        }
        all.Sort((a, b) => a.Time.CompareTo(b.Time));
        return all;
    }

    private List<Entry> ParseFile(FileInfo file)
    {
        var signature = $"{file.LastWriteTimeUtc.Ticks}:{file.Length}";
        if (_fileCache.TryGetValue(file.FullName, out var hit) && hit.Signature == signature)
            return hit.Entries;

        var entries = new List<Entry>();
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("\"usage\"", StringComparison.Ordinal))
                    continue;
                if (ParseLine(line) is { } entry)
                    entries.Add(entry);
            }
        }
        catch (IOException)
        {
            return hit.Entries ?? [];
        }
        _fileCache[file.FullName] = (signature, entries);
        return entries;
    }

    internal static Entry? ParseLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("timestamp", out var ts) || !DateTimeOffset.TryParse(ts.GetString(), out var time))
                return null;

            long Get(string name) => usage.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
            var tokens = Get("input_tokens") + Get("output_tokens") + Get("cache_creation_input_tokens");
            var id = (message.TryGetProperty("id", out var mid) ? mid.GetString() : "") + ":" +
                     (root.TryGetProperty("requestId", out var rid) ? rid.GetString() : "");
            return new Entry(time, tokens, id);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
