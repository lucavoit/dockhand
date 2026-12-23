// Sample app for Dockhand Connect. Run it with Dockhand running:
//
//     dotnet run
//
// The first time, Dockhand asks you to allow "C# sample". Then open the Dockhand editor and look for the
// group "C# sample" in the action list: "Timer" (a countdown with a progress ring) and "Counter"
// (counts presses and shows them with a badge). "Ping" shows how press and picture are separate things: it
// comes with the picture of "Uptime" (a live clock), and in the editor you can change either on its own.
// The editor also offers a menu kind "App list" that shows this app's "scenes"; whatever you pick on the deck
// is printed here.
using DockhandConnectSample;

var tokenFile = Path.Combine(AppContext.BaseDirectory, "dockhand-token.txt");
using var dock = new DockhandConnection("csharp-sample", "C# sample", tokenFile);

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

Console.WriteLine("Asking Dockhand to connect (a dialog may appear)…");
await dock.RegisterAsync(stop.Token);

// What this app offers. Each option becomes a field in the editor's form for the key.
await dock.DeclareActionsAsync(
[
    new ActionDef("timer", "Timer") with
    {
        Description = "Counts down and shows the time left as a ring",
        Icon = "timer", Live = true,
        Options =
        [
            OptionDef.Integer("seconds", "Seconds", min: 1, max: 3600, @default: 10),
            OptionDef.Color("accent", "Colour", "#f59e0b"),
            OptionDef.Toggle("sound", "Beep when done", @default: true),
        ],
    },
    new ActionDef("counter", "Counter") with
    {
        Description = "Counts presses",
        Icon = "plus", Live = true,
        Options = [OptionDef.Text("label", "Key text", "Presses"), OptionDef.Integer("step", "Add per press", 1, 100, 1)],
    },
    // A press action and a picture that belong together by default. Each can be replaced separately.
    new ActionDef("ping", "Ping") with
    {
        Description = "Prints a line here; shows the uptime picture unless you choose another",
        Icon = "radio", Display = "uptime",
    },
    new ActionDef("uptime", "Uptime") with
    {
        Description = "A picture only: how long this app has been running",
        Placement = "screen", Icon = "clock", Live = true,
    },
], stop.Token);

// A list for the "App list" menu on the deck (Menus > Shows: App list > List).
await dock.SetListAsync("scenes",
[
    new ListItem("day", "Daylight", "sun"),
    new ListItem("evening", "Evening", "moon"),
    new ListItem("movie", "Movie", "film"),
], stop.Token);

Console.WriteLine("Connected. Put 'Timer' or 'Counter' on a key in the Dockhand editor. Ctrl+C quits.");

var counts = new Dictionary<string, int>();
var started = DateTime.UtcNow;
var faces = new HashSet<string>(); // keys that show the uptime picture
_ = Task.Run(async () =>
{
    while (!stop.IsCancellationRequested)
    {
        var up = DateTime.UtcNow - started;
        foreach (var key in faces.ToArray())
            await dock.PushStateAsync(key, new KeyState { Title = "Uptime", Value = $"{(int)up.TotalMinutes}:{up.Seconds:00}" }, stop.Token);
        await Task.Delay(1000, stop.Token);
    }
});
await foreach (var e in dock.EventsAsync(stop.Token))
{
    Console.WriteLine($"{e.Kind} {e.Action} {e.Instance} {e.Label}");
    switch (e.Kind, e.Action)
    {
        case ("press", "timer") when e.Instance is { } key:
            _ = Countdown(dock, key, e.OptionInt("seconds", 10), e.Option("accent"), stop.Token);
            break;
        case ("press", "counter") when e.Instance is { } key:
            counts[key] = counts.GetValueOrDefault(key) + e.OptionInt("step", 1);
            await dock.PushStateAsync(key, new KeyState { Title = e.Option("label"), Value = counts[key].ToString() }, stop.Token);
            break;
        case ("appear", "counter") when e.Instance is { } key:
            // Dockhand keeps no state for us across restarts: show what we know.
            await dock.PushStateAsync(key, new KeyState { Title = e.Option("label"), Value = counts.GetValueOrDefault(key).ToString() }, stop.Token);
            break;
        case ("appear", "uptime") when e.Instance is { } key:
            faces.Add(key); // the picture is on a key now; keep it updated while it is
            break;
        case ("disappear", "uptime") when e.Instance is { } key:
            faces.Remove(key);
            break;
        case ("press", "ping"):
            Console.WriteLine("Ping!");
            break;
        case ("pick", _):
            Console.WriteLine($"Scene picked on the deck: {e.Label} ({e.Value})");
            break;
    }
}

static async Task Countdown(DockhandConnection dock, string key, int seconds, string? accent, CancellationToken ct)
{
    try
    {
        for (var left = seconds; left >= 0; left--)
        {
            await dock.PushStateAsync(key, new KeyState { Title = "Timer", Value = $"{left}s", Progress = (double)left / seconds, Color = accent, Busy = left > 0 }, ct);
            await Task.Delay(1000, ct);
        }
        var done = new KeyState { Title = "Done" };
        done.Clear.UnionWith(["value", "progress"]); // send null: take the value and the ring off
        await dock.PushStateAsync(key, done, ct);
    }
    catch (OperationCanceledException)
    {
    }
}
