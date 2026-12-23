using System.Diagnostics;
using System.Runtime.InteropServices;
using Dockhand.Actions;
using Dockhand.Actions.AiUsage;
using Dockhand.Actions.Toggl;
using Dockhand.Core;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Security;
using Dockhand.Device;
using Dockhand.Host;
using HidSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

// Dockhand                       run the deck (what the logon task starts)
// Dockhand start                 run the deck in the background and return
// Dockhand edit                  open the settings editor (also: left-click the tray icon)
// Dockhand popup                 toggle the on-screen deck (also: the shortcut, the tray)
// Dockhand profile export|import <file>   one-file profile with its images
// Dockhand stats                 key press counts and never-used keys
// Dockhand detect                list connected decks and their USB ids (tell us your model)
// Dockhand test                  light every key and print presses/knob turns (the hardware spike)
// Dockhand loadtest [file] [--quick]   measure processor, memory and speed on a deck in memory
// Dockhand ctl status|page …     talk to the running instance
// Dockhand secret set <name>     store a token in Windows Credential Manager
// Dockhand copilot-login         one-time GitHub sign-in for the Copilot quota
// Dockhand toggl projects        list Toggl project ids and colours for profile.json
// Dockhand autostart enable|disable [--all-users]
// Options: --profile <path>  --data <dir>

AttachToParentConsole();

var options = Options.Parse(args);
var paths = new DeckPaths(options.Profile, options.Data);

try
{
    return options.Verb switch
    {
        null or "run" => Run(paths, options.NoTray, defaultPaths: options is { Profile: null, Data: null }),
        "start" => StartDetached(),
        "edit" => Edit(paths),
        "popup" => await ControlPipe.SendAsync("popup"),
        "profile" when options.Rest is ["export", var file] => ExportProfile(paths, file),
        "profile" when options.Rest is ["import", var file] => ImportProfile(paths, file),
        "stats" => Stats(paths),
        "detect" => Detect(),
        "test" => await TestPatternAsync(),
        "loadtest" => await LoadTest.RunAsync(options.Rest),
        "ctl" => await ControlPipe.SendAsync(string.Join(' ', options.Rest)),
        "secret" => Secret(options.Rest),
        "copilot-login" => await CopilotLoginAsync(paths, ownWindow: options.Rest.Contains("--window")),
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

static int Run(DeckPaths paths, bool noTray, bool defaultPaths)
{
    Mutex? mutex = null;
    var first = false;
    try
    {
        mutex = new Mutex(initiallyOwned: true, @"Local\Dockhand", out first);
    }
    catch (UnauthorizedAccessException)
    {
        // Held by an instance running as administrator.
    }
    using var single = mutex;
    if (!first)
    {
        Console.Error.WriteLine("Dockhand is already running.");
        return 0;
    }
    try
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal;
    }
    catch
    {
    }

    var firstRun = SeedProfile(paths);

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    builder.Logging.ClearProviders();
    builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
    builder.Logging.AddProvider(new FileLoggerProvider(paths.LogsDirectory));
    builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);
    builder.Logging.AddFilter("Microsoft.Hosting", LogLevel.Warning);
    builder.Services.AddSingleton<Dockhand.Core.Connect.IConnectApproval, Dockhand.Host.ConnectPrompt>(); // before AddDeckRuntime: it keeps the first registration
    builder.Services.AddDeckRuntime(paths);
    builder.Services.AddBuiltInActions();
    builder.Services.AddHostedService<ControlPipe>();
    builder.Services.AddHostedService<Dockhand.Core.Connect.ConnectServer>();
    builder.Services.AddHostedService<Dockhand.Core.Configuration.ProfileBackup>();
    builder.Services.AddSingleton<Dockhand.Core.Remote.RemoteServer>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Dockhand.Core.Remote.RemoteServer>());
    if (OperatingSystem.IsWindows())
    {
        builder.Services.AddSingleton<Dockhand.Core.Popups.IPopupDisplay, Dockhand.Host.Tray.PopupOverlay>();
        builder.Services.AddSingleton<Dockhand.Core.Popups.IDeckOverlay, Dockhand.Host.Tray.DeckOverlay>();
    }

    if (OperatingSystem.IsWindows() && !noTray)
        builder.Services.AddHostedService<Dockhand.Host.Tray.TrayIcon>();

    using var host = builder.Build();
    // The very first start opens the editor by itself, with the getting-started wizard.
    if (firstRun && !noTray && defaultPaths)
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.Register(() =>
        {
            if (OperatingSystem.IsWindows())
                Dockhand.Host.Tray.TrayIcon.OpenEditor();
        });
    host.Run();
    return 0;
}

/// <summary>The editor runs in its own process on an STA thread (Windows UI requirement); the deck keeps running.</summary>
static int Edit(DeckPaths paths)
{
    SeedProfile(paths);
    var code = 0;
    var ui = new Thread(() => code = Dockhand.Editor.EditorApp.Run(paths, []));
    if (OperatingSystem.IsWindows())
        ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
    return code;
}

/// <summary>Starts the deck in the background and returns at once (used by the installer).</summary>
static int StartDetached()
{
    if (OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess)
        Console.Error.WriteLine("Warning: this is an administrator terminal, so Dockhand and everything its keys start run as administrator too.");
    var exe = Environment.ProcessPath!;
    using var _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory });
    return 0;
}

/// <summary>First run: copy the example so there is something to edit. True if it was the first run.</summary>
static bool SeedProfile(DeckPaths paths) =>
    FirstRun.Seed(paths, Path.Combine(AppContext.BaseDirectory, "profile.example.json"));

static int ExportProfile(DeckPaths paths, string file)
{
    if (!file.EndsWith(ProfileArchive.Extension, StringComparison.OrdinalIgnoreCase))
        file += ProfileArchive.Extension;
    var files = ProfileArchive.Export(File.ReadAllText(paths.ProfilePath), file);
    Console.WriteLine($"Exported to {Path.GetFullPath(file)} with {files} picture(s). Scripts, programs and secrets are not included.");
    return 0;
}

static int ImportProfile(DeckPaths paths, string file)
{
    var json = ProfileArchive.Import(file, paths.AssetsDirectory);
    if (File.Exists(paths.ProfilePath))
    {
        var backup = $"{paths.ProfilePath}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
        File.Copy(paths.ProfilePath, backup);
        Console.WriteLine($"Previous profile kept as {backup}");
    }
    File.WriteAllText(paths.ProfilePath, json);
    Console.WriteLine("Imported. The running deck picks it up by itself.");
    return 0;
}

static int Stats(DeckPaths paths)
{
    var data = Dockhand.Core.Runtime.PressStats.Load(paths.StatsPath) ?? new Dockhand.Core.Runtime.PressStats.Data();
    var profile = ProfileJson.Parse(File.ReadAllText(paths.ProfilePath));
    Console.WriteLine($"Presses since {data.Since:d}:");
    foreach (var (id, e) in data.Keys.OrderByDescending(k => k.Value.Count))
        Console.WriteLine($"  {e.Count,6}  {id,-18} {e.Action}  (last {e.Last:g})");
    var unused = Dockhand.Core.Runtime.PressStats.Unused(profile, data).ToList();
    Console.WriteLine(unused.Count == 0 ? "Every key has been used." : $"Never pressed ({unused.Count}):");
    foreach (var (page, control, action, title) in unused)
        Console.WriteLine($"  {page}/{control}  {title ?? action}");
    return 0;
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
        Console.Error.WriteLine("No usable deck found. Run 'Dockhand detect'.");
        return 1;
    }
    Console.WriteLine($"Testing {candidate.Model}. Press keys, buttons and knobs; Ctrl+C to stop.");
    using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole());
    using var connection = new DeckConnection(source.Open(candidate), candidate, loggers.CreateLogger("deck"));
    var stopwatch = Stopwatch.StartNew();
    connection.Input += e => Console.WriteLine($"{stopwatch.ElapsedMilliseconds,7} ms  {e.Control,-8} {e.Kind}{(e.Kind == InputKind.Turn ? $" {e.Delta:+0;-0}" : "")}");
    connection.Faulted += ex => Console.Error.WriteLine("Disconnected: " + ex.Message);
    connection.Start(brightness: 80);

    var t0 = stopwatch.ElapsedMilliseconds;
    for (var key = 0; key < candidate.Model.DisplayKeys; key++)
    {
        var k = key;
        connection.QueueFrame(k, KeyRenderer.Render(candidate.Model, c => TestPattern.Draw(c, k)));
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
            Console.Error.WriteLine("Usage: Dockhand secret set|delete <name>   (names used today: toggl, copilot)");
            return 2;
    }
}

static async Task<int> CopilotLoginAsync(DeckPaths paths, bool ownWindow)
{
    if (!ownWindow)
        return await SignInAsync();

    // Started by the Copilot key: there is no terminal, so open one and keep it until the result was read.
    if (OperatingSystem.IsWindows())
    {
        FreeConsole(); // the terminal Dockhand was started from, if any
        AllocConsole();
        Console.Title = "Dockhand: sign in to Copilot";
    }
    try
    {
        var result = await SignInAsync();
        Console.WriteLine("You can close this window. It closes by itself in 5 seconds.");
        await Task.Delay(TimeSpan.FromSeconds(5));
        return result;
    }
    catch (Exception ex)
    {
        Console.WriteLine();
        Console.WriteLine($"Sign-in failed: {ex.Message}");
        Console.WriteLine("Press the key on the deck to try again. This window closes in 30 seconds.");
        await Task.Delay(TimeSpan.FromSeconds(30));
        return 1;
    }

    async Task<int> SignInAsync()
    {
        using var provider = CliServices(paths);
        await provider.GetRequiredService<CopilotQuotaClient>().LoginAsync(Console.WriteLine, CancellationToken.None, OpenBrowser);
        Console.WriteLine("Signed in. Token saved to Windows Credential Manager as Dockhand:copilot.");
        return 0;
    }
}

static void OpenBrowser(string url)
{
    try
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
    {
        // No browser: the address is on screen.
    }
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
        Dockhand [--no-tray]              run the deck
        Dockhand start                    run the deck in the background and return
        Dockhand edit                     open the settings editor (or left-click the tray icon)
        Dockhand popup                    open or close the on-screen deck (default shortcut Ctrl+Alt+D)
        Dockhand profile export|import <file.dockhand>   profile plus its images in one file
        Dockhand stats                    how often each key was pressed, and keys never used
        Dockhand detect                   list connected decks and their USB ids
        Dockhand test                     light every key and print input (hardware check)
        Dockhand loadtest [report.md]     what Dockhand costs this PC, measured without touching the deck
        Dockhand ctl <command>            status | page <name> | next | prev | brightness <n> | sleep | wake | reload | quit
        Dockhand secret set|delete <name> store a token in Windows Credential Manager
        Dockhand copilot-login            one-time GitHub sign-in for the Copilot quota
        Dockhand toggl projects           list Toggl projects for profile.json
        Dockhand autostart enable|disable [--all-users]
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

[DllImport("kernel32.dll")]
static extern bool AllocConsole();

[DllImport("kernel32.dll")]
static extern bool FreeConsole();

internal sealed record Options(string? Verb, string[] Rest, string? Profile, string? Data, bool NoTray)
{
    public static Options Parse(string[] args)
    {
        string? profile = null, data = null;
        var noTray = false;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
                case "--data" when i + 1 < args.Length: data = args[++i]; break;
                case "--no-tray": noTray = true; break;
                default: rest.Add(args[i]); break;
            }
        }
        return new Options(rest.FirstOrDefault(), [.. rest.Skip(1)], profile, data, noTray);
    }
}
