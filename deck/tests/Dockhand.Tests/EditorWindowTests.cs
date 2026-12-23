#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Dockhand.Core;
using Dockhand.Core.Configuration;
using Dockhand.Core.Connect;
using Dockhand.Editor;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>Drives the real editor window without a screen.</summary>
public abstract class EditorWindowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-shelf-" + Guid.NewGuid().ToString("N"));

    protected EditorWindowTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    protected const string Desk = """
        { "id": "desk", "name": "Scene Desk", "actions": [
            { "id": "scene", "name": "Switch scene", "display": "live", "icon": "clapperboard" },
            { "id": "live", "name": "Live status", "placement": "screen", "icon": "radio" },
            { "id": "zoom", "name": "Zoom", "placement": "knob", "icon": "zoom-in" } ],
          "lists": { "scenes": [ { "value": "1", "label": "Intro" }, { "value": "2", "label": "Main" } ] } }
        """;

    private protected EditorSession Session(string profile, bool app = false)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, profile);
        var paths = new DeckPaths(path, Path.Combine(_dir, "data"));
        if (app)
        {
            Directory.CreateDirectory(paths.ConnectAppsDirectory);
            File.WriteAllText(Path.Combine(paths.ConnectAppsDirectory, "desk.json"), Desk);
        }
        return new EditorSession(paths, new ActionCatalogView(connectDirectory: paths.ConnectAppsDirectory),
            new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
    }

    private protected static async Task WithWindow(EditorSession session, Func<Driver, Task> test, int height = 900)
    {
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using (session)
            {
                var window = new MainWindow(session) { Width = 1180, Height = height };
                window.Show();
                var driver = new Driver(window, session);
                await driver.Settle();
                await test(driver);
                window.Close();
            }
            return true;
        }, CancellationToken.None);
    }

    private protected sealed class Driver(MainWindow window, EditorSession session)
    {
        public MainWindow Window => window;
        public EditorSession Session => session;

        public async Task Settle()
        {
            for (var i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(15);
            }
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        public T? Try<T>(string name) where T : Avalonia.Controls.Control => window.GetLogicalDescendants().OfType<T>().SingleOrDefault(c => c.Name == name);

        public T Find<T>(string name) where T : Avalonia.Controls.Control => Try<T>(name) ?? throw new InvalidOperationException($"No {name}");

        public List<Button> Tiles => [.. Find<StackPanel>("ShelfTiles").GetLogicalDescendants().OfType<Button>().Where(b => b.Name!.StartsWith("Tile_", StringComparison.Ordinal))];

        public async Task Click(string name)
        {
            Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
        }

        /// <summary>The point at a fraction of a control's size.</summary>
        public Point At(Avalonia.Controls.Control control, double x = 0.5, double y = 0.5) =>
            control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window)!.Value;

        public void Hold(string tile, Point to)
        {
            Find<Button>(tile).BringIntoView(); // scrolling the shelf there first, as one has to
            Dispatcher.UIThread.RunJobs();
            var from = At(Find<Button>(tile), 0.5, 0.3);
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Vector(0, -12));
            window.MouseMove(to);
        }

        public async Task Drag(string tile, Point to)
        {
            Hold(tile, to);
            window.MouseUp(to, MouseButton.Left);
            await Settle();
        }

        public Task DragTo(string tile, Control control, double y = 0.5) => Drag(tile, At(window.FrameOf(control), 0.5, y));

        public void Shot(string name)
        {
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
                return;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.CaptureRenderedFrame()!.Save(Path.Combine(output, name));
        }

        public string[] Entries(string menu) => [.. (session.MenuOf(menu)!.Entries ?? []).Select(e => e.Action)];
    }

    protected const string Plain = """{ "startPage": "main", "pages": { "main": { "keys": [ { "action": "system.url", "settings": { "url": "https://example.com", "label": "Board" } } ], "knobs": [ { "action": "deck.brightness" } ] } } }""";
}
