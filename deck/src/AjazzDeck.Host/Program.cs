using System.Diagnostics;
using System.Runtime.InteropServices;
using AjazzDeck.Actions;
using AjazzDeck.Actions.AiUsage;
using AjazzDeck.Actions.Toggl;
using AjazzDeck.Core;
using AjazzDeck.Core.Configuration;
using AjazzDeck.Core.Rendering;
using AjazzDeck.Core.Security;
using AjazzDeck.Device;
using AjazzDeck.Host;
using HidSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

// AjazzDeck                       run the deck (what the logon task starts)
// AjazzDeck start                 run the deck in the background and return
// AjazzDeck detect                list connected decks and their USB ids (tell us your model)
// AjazzDeck test                  light every key and print presses/knob turns (the hardware spike)
// AjazzDeck ctl status|page …     talk to the running instance
// AjazzDeck secret set <name>     store a token in Windows Credential Manager
// AjazzDeck copilot-login         one-time GitHub sign-in for the Copilot quota
// AjazzDeck toggl projects        list Toggl project ids and colours for profile.json
// AjazzDeck autostart enable|disable [--all-users]
// Options: --profile <path>  --data <dir>

AttachToParentConsole();

var options = Options.Parse(args);
var paths = new DeckPaths(options.Profile, options.Data);

try
{
    return options.Verb switch
    {
        null or "run" => Run(paths),
        "start" => StartDetached(),
        "detect" => Detect(),
        "test" => await TestPatternAsync(),
        "ctl" => await ControlPipe.SendAsync(string.Join(' ', options.Rest)),
        "secret" => Secret(options.Rest),
        "copilot-login" => await CopilotLoginAsync(paths),
        "toggl" when options.Rest is ["projects"] => await TogglProjectsAsync(paths),
        "autostart" when OperatingSystem.IsWindows() && options.Rest is ["enable", ..] => Autostart.Enable(options.Rest.Contains("--all-users")),
        "autostart" when OperatingSystem.IsWindows() && options.Rest is ["disable", ..] => Autostart.Disable(),
        _ => Usage(),
    };
}
catch (Exception ex) when (options.Verb is not (null or "run"))
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static int Run(DeckPaths paths)
{
    using var single = new Mutex(initiallyOwned: true, @"Local\AjazzDeck", out var first);
    if (!first)
    {
        Console.Error.WriteLine("AjazzDeck is already running.");
        return 0;
    }
    try
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal;
    }
    catch
    {
    }

    Directory.CreateDirectory(paths.ConfigDirectory);
    SeedProfile(paths);

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    builder.Logging.ClearProviders();
    builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
    builder.Logging.AddProvider(new FileLoggerProvider(paths.LogsDirectory));
    builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);
    builder.Logging.AddFilter("Microsoft.Hosting", LogLevel.Warning);
    builder.Services.AddDeckRuntime(paths);
    builder.Services.AddBuiltInActions();
    builder.Services.AddHostedService<ControlPipe>();

    using var host = builder.Build();
    host.Run();
    return 0;
}

/// <summary>Starts the deck in the background and returns at once (used by the installer).</summary>
static int StartDetached()
{
    var exe = Environment.ProcessPath!;
    using var _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory });
    return 0;
}

/// <summary>First run: copy the example so there is something to edit.</summary>
static void SeedProfile(DeckPaths paths)
{
    var example = Path.Combine(AppContext.BaseDirectory, "profile.example.json");
    if (!File.Exists(paths.ProfilePath) && File.Exists(example))
        File.Copy(example, paths.ProfilePath);
}

static int Detect()
{
    var devices = DeviceList.Local.GetHidDevices().ToList();
    var found = false;
    foreach (var group in devices.GroupBy(d => (d.VendorID, d.ProductID)))
    {
        var model = DeviceModels.Find((ushort)group.Key.VendorID, (ushort)group.Key.ProductID);
        if (model is null && group.Key.VendorID != 0x0300)
            continue;
        found = true;
        var name = TryGet(() => group.First().GetProductName()) ?? "?";
        Console.WriteLine($"{group.Key.VendorID:X4}:{group.Key.ProductID:X4}  {name}  ->  {model?.ToString() ?? "unknown model, please report"}");
        foreach (var d in group)
            Console.WriteLine($"    interface max in/out {d.GetMaxInputReportLength()}/{d.GetMaxOutputReportLength()}  {d.DevicePath}");
    }
    if (!found)
        Console.WriteLine("No Ajazz/Mirabox deck found. Is it plugged in (and the Stream Dock software closed)?");
    var source = new HidSharpDeviceSource();
    foreach (var c in source.Enumerate())
        Console.WriteLine($"Usable: {c.Model} serial={c.SerialNumber ?? "-"}");
    return found ? 0 : 1;
}

static async Task<int> TestPatternAsync()
{
    using var source = new HidSharpDeviceSource();
    var candidate = source.Enumerate().FirstOrDefault();
    if (candidate is null)
    {
        Console.Error.WriteLine("No usable deck found. Run 'AjazzDeck detect'.");
        return 1;
    }
    Console.WriteLine($"Testing {candidate.Model}. Press keys, buttons and knobs; Ctrl+C to stop.");
    using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole());
    using var connection = new DeckConnection(source.Open(candidate), candidate, loggers.CreateLogger("deck"));
    var stopwatch = Stopwatch.StartNew();
    connection.Input += e => Console.WriteLine($"{stopwatch.ElapsedMilliseconds,7} ms  {e.Control,-8} {e.Kind}{(e.Kind == InputKind.Turn ? $" {e.Delta:+0;-0}" : "")}");
    connection.Faulted += ex => Console.Error.WriteLine("Disconnected: " + ex.Message);
    connection.Start(brightness: 80);

    string[] colors = ["#ef4444", "#f59e0b", "#34d399", "#38bdf8", "#a78bfa", "#f472b6"];
    var t0 = stopwatch.ElapsedMilliseconds;
    for (var key = 0; key < candidate.Model.DisplayKeys; key++)
    {
        var k = key;
        connection.QueueFrame(k, KeyRenderer.Render(candidate.Model, c =>
        {
            c.Clear(colors[k % colors.Length]);
            c.Text((k + 1).ToString(), KeyCanvas.Center, 92, 72, SKColors.White, FontWeight.Bold);
            c.Text("▲ top", KeyCanvas.Center, 26, 18, SKColors.White, FontWeight.SemiBold); // shows if rotation is right
        }));
    }
    Console.WriteLine($"Queued {candidate.Model.DisplayKeys} frames in {stopwatch.ElapsedMilliseconds - t0} ms (rendering + encoding).");
    Console.WriteLine("Each key should show its number upright with '▲ top' at the top, numbered left to right, top to bottom.");

    var done = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
    connection.Faulted += _ => done.TrySetResult();
    await done.Task;
    return 0;
}

static int Secret(string[] rest)
{
    var store = SecretStore.CreateDefault();
    switch (rest)
    {
        case ["set", var name]:
            Console.Write($"Value for '{name}' (input hidden): ");
            var value = ReadHidden();
            store.Set(name, value);
            Console.WriteLine("Saved.");
            return 0;
        case ["delete", var name]:
            store.Delete(name);
            Console.WriteLine("Deleted.");
            return 0;
        default:
            Console.Error.WriteLine("Usage: AjazzDeck secret set|delete <name>   (names used today: toggl, copilot)");
            return 2;
    }
}

static async Task<int> CopilotLoginAsync(DeckPaths paths)
{
    using var provider = CliServices(paths);
    await provider.GetRequiredService<CopilotQuotaClient>().LoginAsync(Console.WriteLine, CancellationToken.None);
    Console.WriteLine("Signed in. Token saved to Windows Credential Manager as AjazzDeck:copilot.");
    return 0;
}

static async Task<int> TogglProjectsAsync(DeckPaths paths)
{
    using var provider = CliServices(paths);
    var api = provider.GetRequiredService<TogglApi>();
    foreach (var p in (await api.ProjectsAsync(CancellationToken.None)).Where(p => p.Active).OrderBy(p => p.Name))
        Console.WriteLine($"\"projectId\": {p.Id}, \"workspaceId\": {p.WorkspaceId}, \"projectName\": \"{p.Name}\", \"projectColor\": \"{p.Color}\"");
    return 0;
}

static ServiceProvider CliServices(DeckPaths paths)
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton(paths);
    services.AddSingleton<ISecretStore>(_ => SecretStore.CreateDefault());
    services.AddBuiltInActions();
    return services.BuildServiceProvider();
}

static string ReadHidden()
{
    if (Console.IsInputRedirected)
        return Console.ReadLine() ?? "";
    var chars = new List<char>();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
            break;
        if (key.Key == ConsoleKey.Backspace && chars.Count > 0)
            chars.RemoveAt(chars.Count - 1);
        else if (!char.IsControl(key.KeyChar))
            chars.Add(key.KeyChar);
    }
    Console.WriteLine();
    return new string([.. chars]);
}

static int Usage()
{
    Console.WriteLine("""
        AjazzDeck                          run the deck
        AjazzDeck start                    run the deck in the background and return
        AjazzDeck detect                   list connected decks and their USB ids
        AjazzDeck test                     light every key and print input (hardware check)
        AjazzDeck ctl <command>            status | page <name> | next | prev | brightness <n> | sleep | wake | reload | quit
        AjazzDeck secret set|delete <name> store a token in Windows Credential Manager
        AjazzDeck copilot-login            one-time GitHub sign-in for the Copilot quota
        AjazzDeck toggl projects           list Toggl projects for profile.json
        AjazzDeck autostart enable|disable [--all-users]
        Options: --profile <path>  --data <dir>
        """);
    return 2;
}

static string? TryGet(Func<string> get)
{
    try { return get(); } catch { return null; }
}

static void AttachToParentConsole()
{
    // A WinExe has no console; attach to the caller's so CLI verbs can print.
    if (OperatingSystem.IsWindows())
        AttachConsole(-1);
}

[DllImport("kernel32.dll")]
static extern bool AttachConsole(int processId);

internal sealed record Options(string? Verb, string[] Rest, string? Profile, string? Data)
{
    public static Options Parse(string[] args)
    {
        string? profile = null, data = null;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
                case "--data" when i + 1 < args.Length: data = args[++i]; break;
                default: rest.Add(args[i]); break;
            }
        }
        return new Options(rest.FirstOrDefault(), [.. rest.Skip(1)], profile, data);
    }
}
