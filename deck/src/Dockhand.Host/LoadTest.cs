using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dockhand.Actions;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Host;

/// <summary>
/// "Dockhand loadtest": runs the real thing on a deck that exists only in memory and measures what it costs.
/// The connected deck, the profile and the settings of this PC stay untouched, and no key it presses does
/// anything outside. Fails (exit code 1) when a limit is passed, so CI notices when a change makes Dockhand heavier.
/// </summary>
internal static class LoadTest
{
    /// <param name="MaxCpu">Percent of one processor core.</param>
    private sealed record Scenario(string Name, string What, string Profile, double MaxCpu, Func<Bench, CancellationToken, Task>? Act = null);

    private sealed record Result(Scenario Scenario, double Cpu, double PicturesPerSecond, double KilobytesPerSecond, double AllocatedPerMinute, double Memory, double? Reaction);

    /// <summary>All of them together, at the end and after collecting garbage.</summary>
    private const double MaxMemory = 110, MaxGrowth = 15, MaxReaction = 100, MaxStart = 5000;
    private const int MaxHandleGrowth = 40;

    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x3002)!;

    public static async Task<int> RunAsync(string[] args)
    {
        var quick = args.Contains("--quick");
        var file = args.FirstOrDefault(a => !a.StartsWith('-'));
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dockhand-load-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var gif = Path.Combine(root, "moving.gif");
            File.WriteAllBytes(gif, MovingGif());
            // For looking into one: --only=lively
            var only = args.FirstOrDefault(a => a.StartsWith("--only=", StringComparison.Ordinal))?["--only=".Length..];
            var scenarios = Scenarios(gif).Where(s => only is null || s.Name.Contains(only, StringComparison.OrdinalIgnoreCase)).ToArray();
            var (report, ok) = await MeasureAsync(root, scenarios, TimeSpan.FromSeconds(quick ? 3 : 7), quick ? 60 : 300);
            Console.WriteLine(report);
            if (file is not null)
                File.WriteAllText(file, report);
            return ok ? 0 : 1;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    // ---- what is measured ----

    private static Scenario[] Scenarios(string gif)
    {
        const string calm = """
            { "action": "info.clock" }, { "action": "audio.mute" }, { "action": "system.launch", "settings": { "path": "none", "label": "Editor" } },
            { "action": "system.url", "settings": { "path": "https://example.com", "label": "Web" } }, { "action": "media.key" }, { "action": "deck.page", "settings": { "page": "second" } }
            """;
        const string lively = """
            { "action": "info.timer" }, { "action": "info.timer", "settings": { "mode": "countdown", "minutes": 90 } }, { "action": "info.stats", "settings": { "metric": "cpu", "interval": 1 } },
            { "action": "info.stats", "settings": { "metric": "ram", "interval": 1 } }, { "action": "audio.mute" }, { "action": "info.clock" }
            """;
        var pictures = string.Join(", ", Enumerable.Repeat($$"""{ "action": "system.launch", "settings": { "path": "none", "icon": {{System.Text.Json.JsonSerializer.Serialize(gif)}} } }""", 6));
        static string Pages(string keys, string visuals) => $$"""{ "visuals": {{visuals}}, "pages": { "main": { "keys": [ {{keys}} ] }, "second": { "keys": [ {{lively}} ] } } }""";
        static string Holiday(string keys, string movement) => $$"""{ "theme": "Christmas", "visuals": { "holidays": { "movement": "{{movement}}" } }, "pages": { "main": { "keys": [ {{keys}} ] }, "second": { "keys": [ {{lively}} ] } } }""";
        const string plain = """{ "liveStates": false, "motion": { "press": "none", "page": "none" } }""";
        const string album = """{ "album": { "keys": "all", "strength": "cover" } }""";

        async Task StartTimers(Bench b, CancellationToken ct)
        {
            b.Press(0);
            b.Press(1);
            await Task.Delay(Timeout.Infinite, ct);
        }
        async Task Hands(Bench b, CancellationToken ct)
        {
            for (var i = 0; ; i++)
            {
                await b.MeasurePressAsync(i % 2, ct);
                await Task.Delay(300, ct);
                if (i % 4 == 3)
                    b.Deck.NextPage();
            }
        }
        async Task Presses(Bench b, CancellationToken ct)
        {
            while (true)
            {
                b.Press(0); // not timed: with a scene the next picture isn't always the answer to a press
                await Task.Delay(300, ct);
            }
        }
        return
        [
            new("Resting", "Ordinary keys, nobody touches the deck", Pages(calm, "{}"), 2),
            new("Lively, visuals off", "Two running timers, PC load twice, mute, clock", Pages(lively, plain), 6, StartTimers),
            new("Lively, visuals on", "The same with live states", Pages(lively, "{}"), 6, StartTimers),
            new("Busy hands", "About three presses a second, a page change after every fourth", Pages(lively, "{}"), 20, Hands),
            new("New song every 3 s", "Album colors on all keys, cover spread over the deck", Pages(lively, album), 10),
            new("Six GIFs", "Every key moves all the time", Pages(pictures, "{}"), 25),
            new("Holiday theme", "A scene moves behind all six keys, about three presses a second", Holiday(calm, "full"), 25, Presses),
            new("Holiday theme, now and then", "The same keys, with something passing by every few seconds", Holiday(calm, "calm"), 20),
        ];
    }

    private static async Task<(string Report, bool Ok)> MeasureAsync(string root, Scenario[] scenarios, TimeSpan time, int pages)
    {
        var flipping = scenarios[0].Profile; // the second page is the lively one in all of them
        var problems = new List<string>();
        void Limit(string what, double value, double max, string unit)
        {
            if (value > max)
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"{what}: {value:0.#} {unit}, the limit is {max:0.#} {unit}"));
        }

        // Asked before anything else runs, so that it's the resting Dockhand of this PC that is measured.
        var running = await RunningAsync(TimeSpan.FromSeconds(Math.Min(10, time.TotalSeconds)));

        var results = new List<Result>();
        double start;
        // The first seconds also cost what .NET spends on compiling, which would count against whatever comes first.
        Console.Error.WriteLine("Warming up …");
        await using (var bench = await Bench.StartAsync(root, flipping))
        {
            start = bench.FirstPicture.TotalMilliseconds;
            await bench.FlipAsync(61); // ends on the page with the timers and the PC's counters, which are slow to open
            bench.Press(0);
            await Task.Delay(3000);
        }
        foreach (var scenario in scenarios)
        {
            Console.Error.WriteLine($"{scenario.Name} …");
            await using var bench = await Bench.StartAsync(root, scenario.Profile);
            using var stop = new CancellationTokenSource();
            var act = scenario.Act?.Invoke(bench, stop.Token) ?? Task.CompletedTask;
            await Task.Delay(time / 5); // what only happens at the start isn't counted
            var before = Reading.Take(bench);
            await Task.Delay(time);
            var after = Reading.Take(bench);
            await stop.CancelAsync();
            try { await act; } catch (OperationCanceledException) { }
            var seconds = (after.Clock - before.Clock).TotalSeconds;
            var result = new Result(scenario, (after.Cpu - before.Cpu).TotalSeconds / seconds * 100, (after.Pictures - before.Pictures) / seconds,
                (after.Bytes - before.Bytes) / 1024.0 / seconds, (after.Allocated - before.Allocated) / 1048576.0 / seconds * 60, after.Memory, bench.Reaction);
            results.Add(result);
            Limit($"Processor in \"{scenario.Name}\"", result.Cpu, scenario.MaxCpu, "% of one core");
            if (result.Reaction is { } reaction)
                Limit($"Time until a pressed key moves in \"{scenario.Name}\"", reaction, MaxReaction, "ms");
        }
        Limit("Time until the first key is lit", start, MaxStart, "ms");

        // Memory that is never given back only shows after a long time, so a long time is squeezed into many page changes.
        Console.Error.WriteLine("Many page changes …");
        double early, late;
        int handles;
        await using (var bench = await Bench.StartAsync(root, flipping))
        {
            await bench.FlipAsync(pages / 2);
            early = Settled(bench);
            handles = Handles();
            await bench.FlipAsync(pages);
            late = Settled(bench);
            handles = Handles() - handles;
        }
        Limit($"Memory kept after {pages} page changes", late - early, MaxGrowth, "MB");
        Limit($"Open handles kept after {pages} page changes", handles, MaxHandleGrowth, "");
        Limit("Memory at the end", late, MaxMemory, "MB");

        var text = new StringBuilder();
        text.AppendLine($"### Load test on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, {Environment.ProcessorCount} cores").AppendLine();
        text.AppendLine("| | Processor, one core | Whole PC | Limit | Pictures/s | KB/s to the deck | Garbage, MB/min | Memory, MB | Press to picture |");
        text.AppendLine("|---|--:|--:|--:|--:|--:|--:|--:|--:|");
        foreach (var r in results)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| **{r.Scenario.Name}**: {r.Scenario.What} | {r.Cpu:0.0} % | {r.Cpu / Environment.ProcessorCount:0.0} % | {r.Scenario.MaxCpu:0} % | {r.PicturesPerSecond:0.0} | {r.KilobytesPerSecond:0} | {r.AllocatedPerMinute:0} | {r.Memory:0} | {(r.Reaction is { } ms ? $"{ms:0} ms" : "")} |"));
        text.AppendLine();
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- First key lit {start:0} ms after the start (limit {MaxStart:0})."));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- {pages} page changes: memory from {early:0.0} to {late:0.0} MB (may grow {MaxGrowth:0}, limit {MaxMemory:0} in all), handles {handles:+0;-0;0}. {GC.GetTotalMemory(false) / 1048576.0:0.0} MB of it is .NET's."));
        foreach (var line in running)
            text.AppendLine(line);
        text.AppendLine();
        text.AppendLine(problems.Count == 0 ? "All within the limits." : "**Over the limit:**");
        foreach (var problem in problems)
            text.AppendLine($"- {problem}");
        return (text.ToString(), problems.Count == 0);
    }

    /// <summary>The Dockhand that already runs on this PC, with the user's own keys.</summary>
    private static async Task<List<string>> RunningAsync(TimeSpan time)
    {
        var lines = new List<string>();
        foreach (var process in Process.GetProcessesByName("Dockhand").Where(p => p.Id != Environment.ProcessId))
        {
            using (process)
            {
                try
                {
                    var (cpu, clock) = (process.TotalProcessorTime, Stopwatch.StartNew());
                    await Task.Delay(time);
                    process.Refresh();
                    var used = (process.TotalProcessorTime - cpu) / clock.Elapsed * 100;
                    lines.Add(string.Create(CultureInfo.InvariantCulture,
                        $"- Running on this PC right now{(process.MainWindowTitle.Length > 0 ? $" ({process.MainWindowTitle})" : "")}: {used:0.0} % of one core, {process.PrivateMemorySize64 / 1048576.0:0} MB."));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // ended meanwhile, or runs as administrator
                }
            }
        }
        return lines;
    }

    private static double Settled(Bench bench)
    {
        bench.WaitUntilQuiet();
        for (var i = 0; i < 2; i++)
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true); // also hands unused memory back to the PC
            GC.WaitForPendingFinalizers();
        }
        return Memory();
    }

    private static double Memory()
    {
        using var me = Process.GetCurrentProcess();
        // The limit is for the published app on Windows. Linux counts address space as private memory, so there it's what is really in use.
        return (OperatingSystem.IsWindows() ? me.PrivateMemorySize64 : me.WorkingSet64) / 1048576.0;
    }

    private static int Handles()
    {
        using var me = Process.GetCurrentProcess();
        return me.HandleCount;
    }

    private sealed record Reading(TimeSpan Clock, TimeSpan Cpu, long Pictures, long Bytes, long Allocated, double Memory)
    {
        private static readonly Stopwatch Watch = Stopwatch.StartNew();

        public static Reading Take(Bench bench)
        {
            using var me = Process.GetCurrentProcess();
            return new(Watch.Elapsed, me.TotalProcessorTime, bench.Stream.Pictures, bench.Stream.Bytes, GC.GetTotalAllocatedBytes(), LoadTest.Memory());
        }
    }

    // ---- Dockhand on a deck in memory ----

    private sealed class Bench : IAsyncDisposable
    {
        private readonly List<double> _reactions = [];
        private readonly IHost _host;

        public MemoryDeck Stream { get; }
        public IDeckController Deck { get; }
        public TimeSpan FirstPicture { get; private init; }

        /// <summary>The middle one of all measured presses, in milliseconds.</summary>
        public double? Reaction => _reactions.Count == 0 ? null : _reactions.Order().ElementAt(_reactions.Count / 2);

        private Bench(IHost host, MemoryDeck stream)
        {
            _host = host;
            Stream = stream;
            Deck = host.Services.GetRequiredService<IDeckController>();
        }

        public static async Task<Bench> StartAsync(string root, string profile)
        {
            var clock = Stopwatch.StartNew();
            var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            var path = Path.Combine(folder, "profile.json");
            File.WriteAllText(path, profile);
            var stream = new MemoryDeck();
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(folder, "data")), new MemorySource(stream));
            builder.Services.AddBuiltInActions();
            builder.Services.AddSingleton<IGroupData, Songs>(); // after the built-in one, so it replaces it
            var host = builder.Build();
            await host.StartAsync();
            while (stream.Pictures == 0 && clock.Elapsed < TimeSpan.FromSeconds(30))
                await Task.Delay(1);
            return new Bench(host, stream) { FirstPicture = clock.Elapsed };
        }

        public void Press(int key)
        {
            Stream.Send(key, true);
            Stream.Send(key, false);
        }

        /// <summary>From the press to the next picture of that key.</summary>
        public async Task MeasurePressAsync(int key, CancellationToken ct)
        {
            var next = Stream.NextPictureOf(key);
            var clock = Stopwatch.StartNew();
            Press(key);
            if (await Task.WhenAny(next, Task.Delay(1000, ct)) == next)
                _reactions.Add(clock.Elapsed.TotalMilliseconds);
            ct.ThrowIfCancellationRequested();
        }

        /// <summary>Changes the page over and over, each one shown to the end.</summary>
        public async Task FlipAsync(int times)
        {
            for (var i = 0; i < times; i++)
            {
                Deck.NextPage();
                await Task.Delay(60);
            }
        }

        public void WaitUntilQuiet()
        {
            Thread.Sleep(1000);
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            if (_host is IAsyncDisposable host)
                await host.DisposeAsync();
        }
    }

    private sealed class MemorySource(MemoryDeck stream) : IHidDeviceSource
    {
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<HidCandidate> Enumerate() => [new(Model, "memory://deck", "LOADTEST")];
        public IHidStream Open(HidCandidate candidate) => stream;
    }

    /// <summary>Takes one report per millisecond, as USB does at most, and only counts what it gets.</summary>
    private sealed class MemoryDeck : IHidStream
    {
        private readonly BlockingCollection<byte[]> _input = [];
        private readonly CancellationTokenSource _closed = new();
        private readonly Lock _gate = new();
        private readonly Dictionary<int, TaskCompletionSource> _waiting = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _free;
        private long _pictures, _bytes;

        public long Pictures => Interlocked.Read(ref _pictures);
        public long Bytes => Interlocked.Read(ref _bytes);

        public void Write(byte[] report)
        {
            Interlocked.Add(ref _bytes, report.Length);
            if (report.Length > 13 && report.AsSpan(6, 3).SequenceEqual("BAT"u8))
            {
                Interlocked.Increment(ref _pictures);
                lock (_gate)
                {
                    if (_waiting.Remove(report[13] - 1, out var waiting))
                        waiting.TrySetResult();
                }
            }
            // Sleeping is far less exact than a millisecond, so the time owed is saved up.
            _free = Math.Max(_free, _clock.Elapsed.TotalMilliseconds) + 1;
            var owed = _free - _clock.Elapsed.TotalMilliseconds;
            if (owed > 15)
                Thread.Sleep((int)owed);
        }

        public Task NextPictureOf(int key)
        {
            lock (_gate)
            {
                if (!_waiting.TryGetValue(key, out var waiting))
                    _waiting[key] = waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return waiting.Task;
            }
        }

        public void Send(int key, bool down)
        {
            var report = new byte[Model.PacketSize + 1];
            "ACK"u8.CopyTo(report.AsSpan(1));
            (report[10], report[11]) = ((byte)(key + 1), down ? (byte)1 : (byte)0);
            _input.Add(report);
        }

        public int Read(byte[] buffer)
        {
            try
            {
                var report = _input.Take(_closed.Token);
                report.CopyTo(buffer, 0);
                return report.Length;
            }
            catch (OperationCanceledException)
            {
                throw new IOException("closed");
            }
        }

        public void Dispose() => _closed.Cancel();
    }

    /// <summary>A new song with a new cover every three seconds.</summary>
    private sealed class Songs : IGroupData
    {
        private readonly Lock _gate = new();
        private (long Number, SKImage Cover)? _now;

        public void Prepare(string show) { }
        public IReadOnlyList<GroupMetric> Metrics() => [];

        public GroupTrack? Track()
        {
            var number = Environment.TickCount64 / 3000;
            lock (_gate)
            {
                if (_now?.Number != number)
                    _now = (number, Cover(number));
                return new GroupTrack($"Song {number}", "Nobody", _now.Value.Cover, true, TimeSpan.Zero, TimeSpan.FromMinutes(3));
            }
        }

        private static SKImage Cover(long number)
        {
            using var surface = SKSurface.Create(new SKImageInfo(300, 300));
            using var paint = new SKPaint();
            for (var i = 0; i < 9; i++)
            {
                paint.Color = SKColor.FromHsl((number * 47 + i * 25) % 360, 70, 30 + i * 5);
                surface.Canvas.DrawRect(i % 3 * 100, i / 3 * 100, 100, 100, paint);
            }
            return surface.Snapshot();
        }
    }

    /// <summary>A moving pattern of 64 × 64 in 12 pictures, stored without compression, which GIF allows.</summary>
    private static byte[] MovingGif()
    {
        const int size = 64, frames = 12;
        using var gif = new MemoryStream();
        void Word(int value) { gif.WriteByte((byte)value); gif.WriteByte((byte)(value >> 8)); }
        gif.Write("GIF89a"u8);
        Word(size);
        Word(size);
        gif.Write([0xF6, 0, 0]); // 128 colors
        for (var i = 0; i < 128; i++)
        {
            var color = SKColor.FromHsl(i * 360f / 128, 80, 50);
            gif.Write([color.Red, color.Green, color.Blue]);
        }
        gif.Write([0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0]); // forever
        for (var frame = 0; frame < frames; frame++)
        {
            gif.Write([0x21, 0xF9, 4, 0, 7, 0, 0, 0, 0x2C, 0, 0, 0, 0]); // 70 ms each
            Word(size);
            Word(size);
            gif.Write([0, 7]);
            // A clear code before every 125 pixels keeps all codes 8 bits wide.
            var data = new List<byte>();
            for (var i = 0; i < size * size; i++)
            {
                if (i % 125 == 0)
                    data.Add(128);
                data.Add((byte)((i % size + i / size * 2 + frame * 128 / frames) % 128));
            }
            data.Add(129);
            foreach (var block in data.Chunk(255))
            {
                gif.WriteByte((byte)block.Length);
                gif.Write(block);
            }
            gif.WriteByte(0);
        }
        gif.WriteByte(0x3B);
        return gif.ToArray();
    }
}
