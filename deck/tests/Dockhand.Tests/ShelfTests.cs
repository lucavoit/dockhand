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

/// <summary>The shelf under the deck: tiles that are dragged onto controls and into menus.</summary>
public sealed class ShelfTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-shelf-" + Guid.NewGuid().ToString("N"));

    public ShelfTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private const string Desk = """
        { "id": "desk", "name": "Scene Desk", "actions": [
            { "id": "scene", "name": "Switch scene", "display": "live", "icon": "clapperboard" },
            { "id": "live", "name": "Live status", "placement": "screen", "icon": "radio" },
            { "id": "zoom", "name": "Zoom", "placement": "knob", "icon": "zoom-in" } ],
          "lists": { "scenes": [ { "value": "1", "label": "Intro" }, { "value": "2", "label": "Main" } ] } }
        """;

    private EditorSession Session(string profile, bool app = false)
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

    private async Task WithWindow(EditorSession session, Func<Driver, Task> test, int height = 900)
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

    private sealed class Driver(MainWindow window, EditorSession session)
    {
        public MainWindow Window => window;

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

    private const string Plain = """{ "startPage": "main", "pages": { "main": { "keys": [ { "action": "system.url", "settings": { "url": "https://example.com", "label": "Board" } } ], "knobs": [ { "action": "deck.brightness" } ] } } }""";

    [Fact]
    public void Picture_and_press_are_assigned_together_or_alone()
    {
        using var session = Session(Plain);
        var key = Control.Key(0);
        Slot Now() => session.SlotOf(key)!;
        Assert.True(session.IsLinked(key));

        // Only the picture: the press stays, with its settings.
        Assert.True(session.Assign(key, "info.clock", KeyPart.Picture));
        Assert.Equal(("system.url", "info.clock"), (Now().Action, Now().Display!.Action));
        Assert.Equal("Board", Now().Settings!.Value.GetProperty("label").GetString());

        // Both: the picture follows the new action.
        session.Assign(key, "system.url", KeyPart.Both);
        Assert.Null(Now().Display);
        Assert.Equal("Board", Now().Settings!.Value.GetProperty("label").GetString()); // same action, same settings

        // Only the press: the key keeps the picture the old action drew.
        session.Assign(key, "system.screenshot", KeyPart.Press);
        Assert.Equal(("system.screenshot", "system.url"), (Now().Action, Now().Display!.Action));
        Assert.Null(Now().Settings);
        Assert.Equal("Board", Now().Display!.Settings!.Value.GetProperty("label").GetString());

        session.Undo();
        Assert.Null(Now().Display);

        // An action replaces a menu, except on a knob, which turns with one and opens the other.
        session.AddMenu(key);
        session.SetMenu(Control.Knob(0), "Menu");
        session.Assign(key, "info.stats", KeyPart.Both);
        session.Assign(Control.Knob(0), "media.volume", KeyPart.Both);
        Assert.Null(Now().Menu);
        Assert.Equal(("media.volume", "Menu"), (session.SlotOf(Control.Knob(0))!.Action, session.SlotOf(Control.Knob(0))!.Menu));

        // What doesn't fit is refused.
        Assert.False(session.Assign(key, "media.volume", KeyPart.Both));
        Assert.False(session.Assign(Control.Button(0), "info.clock", KeyPart.Both));
        Assert.Equal("Needs a knob", session.WhyNot("media.volume", key));
        Assert.Equal("Needs a screen", session.WhyNot("info.clock", Control.Button(0)));
    }

    [Fact]
    public void The_link_takes_picture_and_press_apart_and_joins_them_again()
    {
        using var session = Session(Plain);
        var key = Control.Key(0);
        var before = session.Catalog.Preview(session.SlotOf(key));
        session.SetLinked(key, false);
        Assert.False(session.IsLinked(key));
        Assert.Equal(KeyPart.Picture, session.ActivePart);
        Assert.Equal(before, session.Catalog.Preview(session.SlotOf(key))); // looks the same
        session.Assign(key, "info.clock", KeyPart.Picture);

        session.SetLinked(key, true);
        Assert.Null(session.SlotOf(key)!.Display);
        Assert.Equal(KeyPart.Both, session.ActivePart);
        session.SetLinked(key, false);
        Assert.Equal("info.clock", session.SlotOf(key)!.Display!.Action); // the earlier picture is back

        session.RemovePress(key);
        Assert.Equal(("", "info.clock"), (session.SlotOf(key)!.Action, session.SlotOf(key)!.Display!.Action));
        session.SetLinked(key, true); // only a picture: it becomes the action
        Assert.Equal("info.clock", session.SlotOf(key)!.Action);

        // A key that shows an action but opens a menu: linked, it shows the menu.
        session.AddMenu(key);
        Assert.False(session.IsLinked(key));
        session.SetLinked(key, true);
        Assert.Equal(("", "Menu"), (session.SlotOf(key)!.Action, session.SlotOf(key)!.Menu));
        session.SetLinked(key, false);
        Assert.Equal(("info.clock", "Menu"), (session.SlotOf(key)!.Action, session.SlotOf(key)!.Menu));
    }

    [Fact]
    public Task Tiles_drop_on_a_third_of_a_key()
    {
        var session = Session(Plain);
        return WithWindow(session, async d =>
        {
            Assert.False(session.Document.Dirty);
            d.Shot("shelf-actions.png");

            d.Hold("Tile_Action_system.hotkey", d.At(d.Window.FrameOf(Control.Key(0)), 0.5, 0.15));
            string[] Zones() => [.. d.Find<Border>("DropZones").GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text!)];
            Assert.Equal(["Picture", "Both", "Press"], Zones());
            d.Shot("shelf-drag.png");
            d.Window.MouseUp(d.At(d.Window.FrameOf(Control.Key(0)), 0.5, 0.15), MouseButton.Left);
            await d.Settle();
            Assert.Equal(("system.url", "system.hotkey"), (session.SlotOf(Control.Key(0))!.Action, session.SlotOf(Control.Key(0))!.Display!.Action));
            Assert.Null(d.Try<Border>("DropZones"));
            d.Shot("shelf-apart.png");

            await d.DragTo("Tile_Action_system.text", Control.Key(0), 0.9);
            Assert.Equal(("system.text", "system.hotkey"), (session.SlotOf(Control.Key(0))!.Action, session.SlotOf(Control.Key(0))!.Display!.Action));
            await d.DragTo("Tile_Action_system.text", Control.Key(0));
            Assert.Equal(("system.text", null), (session.SlotOf(Control.Key(0))!.Action, session.SlotOf(Control.Key(0))!.Display));

            await d.DragTo("Tile_Action_system.text", Control.Button(1));
            Assert.Equal("system.text", session.SlotOf(Control.Button(1))!.Action);
            Assert.Equal(Control.Button(1), session.Selected);

            // The clock does nothing when pressed, and a volume tile needs a knob.
            d.Hold("Tile_Action_info.clock", d.At(d.Window.FrameOf(Control.Key(2))));
            Assert.Equal(["Picture only"], Zones());
            d.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            d.Window.MouseUp(d.At(d.Window.FrameOf(Control.Key(2))), MouseButton.Left);
            await d.Settle();
            Assert.Null(session.SlotOf(Control.Key(2)));
            d.Hold("Tile_Action_media.volume", d.At(d.Window.FrameOf(Control.Key(2))));
            Assert.Equal(["Needs a knob"], Zones());
            d.Window.MouseUp(d.At(d.Window.FrameOf(Control.Key(2))), MouseButton.Left);
            await d.Settle();
            Assert.Null(session.SlotOf(Control.Key(2)));
            await d.DragTo("Tile_Action_media.volume", Control.Knob(1));
            Assert.Equal("media.volume", session.SlotOf(Control.Knob(1))!.Action);
        });
    }

    [Fact]
    public Task A_click_changes_the_marked_half()
    {
        var session = Session(Plain);
        return WithWindow(session, async d =>
        {
            Slot Now() => session.SlotOf(Control.Key(0))!;
            await d.Click("Link");
            await d.Click("Tile_Action_info.clock");
            Assert.Equal(("system.url", "info.clock"), (Now().Action, Now().Display!.Action));
            await d.Click("HalfPress");
            await d.Click("Tile_Action_system.text");
            Assert.Equal(("system.text", "info.clock"), (Now().Action, Now().Display!.Action));
            await d.Click("Link");
            await d.Click("Tile_Action_system.screenshot");
            Assert.Equal(("system.screenshot", null), (Now().Action, Now().Display));

            // A real click, not a drag, does the same.
            var at = d.At(d.Find<Button>("Tile_Action_system.url"));
            d.Window.MouseDown(at, MouseButton.Left);
            d.Window.MouseUp(at, MouseButton.Left);
            await d.Settle();
            Assert.Equal("system.url", Now().Action);

            await d.Click("Tile_Action_media.volume");
            Assert.Contains("Needs a knob", d.Find<TextBlock>("ShelfNote").Text);
            Assert.Equal("system.url", Now().Action);

            d.Find<TextBox>("ShelfSearch").Text = "volume";
            await d.Settle();
            Assert.Equal(["Tile_Action_media.key", "Tile_Action_media.volume"], d.Find<WrapPanel>("ShelfTiles").Children.Select(c => c.Name).Where(n => n!.StartsWith("Tile_Action_media", StringComparison.Ordinal)).Order());
        });
    }

    [Fact]
    public Task Menus_are_made_opened_and_filled_from_the_shelf()
    {
        var session = Session(Plain);
        return WithWindow(session, async d =>
        {
            await d.Click("ShelfMenus");
            await d.DragTo("Tile_NewMenu_", Control.Key(1));
            Assert.Equal("Menu", session.SlotOf(Control.Key(1))!.Menu);
            Assert.Equal("Menu", session.FillingMenu);

            // The drawer now offers only what works as an entry; the sidebar takes it anywhere.
            Assert.Null(d.Try<Button>("Tile_Action_info.clock"));
            Assert.Null(d.Try<Button>("Tile_Menu_Menu"));
            await d.Drag("Tile_Action_system.url", d.At(d.Find<Border>("MenuEntryHint")));
            await d.Click("Tile_Action_system.text");
            Assert.Equal(["system.url", "system.text"], d.Entries("Menu"));
            Assert.NotNull(d.Try<StackPanel>("MenuEntryForm")); // the new one is open
            await d.Click("Tile_Action_system.hotkey");

            var first = d.Find<Button>("Grip_0");
            d.Hold("Tile_Action_deck.page", d.At(first, 0.5, 0.1));
            Assert.NotNull(d.Try<Border>("InsertLine"));
            d.Shot("shelf-menu-insert.png");
            d.Window.MouseUp(d.At(first, 0.5, 0.1), MouseButton.Left);
            await d.Settle();
            Assert.Equal(["deck.page", "system.url", "system.text", "system.hotkey"], d.Entries("Menu"));

            // Close the open form, so that the whole list is in view.
            ((Button)d.Find<StackPanel>("MenuEntries").Children.OfType<Grid>().First().Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await d.Settle();
            Assert.Null(d.Try<StackPanel>("MenuEntryForm"));
            var grip = d.At(d.Find<Button>("Grip_0"));
            var end = d.At(d.Find<Button>("Grip_3"), 0.5, 0.95);
            d.Window.MouseDown(grip, MouseButton.Left);
            d.Window.MouseMove(grip + new Vector(0, 12));
            d.Window.MouseMove(end);
            d.Window.MouseUp(end, MouseButton.Left);
            await d.Settle();
            Assert.Equal(["system.url", "system.text", "system.hotkey", "deck.page"], d.Entries("Menu"));
            session.Undo();
            await d.Settle();
            Assert.Equal("deck.page", d.Entries("Menu")[0]);

            // Dropping an entry outside changes nothing.
            grip = d.At(d.Find<Button>("Grip_1"));
            d.Window.MouseDown(grip, MouseButton.Left);
            d.Window.MouseMove(grip + new Vector(-40, 0));
            d.Window.MouseMove(d.At(d.Window.FrameOf(Control.Key(4))));
            d.Window.MouseUp(d.At(d.Window.FrameOf(Control.Key(4))), MouseButton.Left);
            await d.Settle();
            Assert.Equal(4, d.Entries("Menu").Length);
            Assert.Null(session.SlotOf(Control.Key(4)));

            await d.Click("AllMenus");
            Assert.Null(session.EditingMenu);
            d.Shot("shelf-menus.png");
            await d.DragTo("Tile_Menu_Menu", Control.Knob(0));
            Assert.Equal(("deck.brightness", "Menu"), (session.SlotOf(Control.Knob(0))!.Action, session.SlotOf(Control.Knob(0))!.Menu));
            d.Shot("shelf-knob-menu.png");
            await d.Click("StopMenu");
            Assert.Null(session.SlotOf(Control.Knob(0))!.Menu);
        });
    }

    [Fact]
    public Task Connected_apps_have_marked_tiles_and_a_ready_menu()
    {
        var session = Session("""{ "startPage": "main", "pages": { "main": { "keys": [ { "action": "app.desk.scene" }, { "action": "app.gone.thing" } ] } } }""", app: true);
        return WithWindow(session, async d =>
        {
            await d.Click("Group_app:desk");
            var tiles = d.Find<WrapPanel>("ShelfTiles").Children.OfType<Button>().ToList();
            Assert.Equal(3, tiles.Count);
            Assert.All(tiles, t => Assert.Contains(t.GetLogicalDescendants().OfType<Border>(), b => b.Name == "AppBadge"));
            Assert.Equal("Dockhand isn't running", d.Find<TextBlock>("AppStatus").Text);
            Assert.False(d.Find<Button>("RemoveApp").IsEnabled);
            d.Shot("shelf-app.png");

            // The app gave "Switch scene" the picture of "Live status". Taking them apart keeps it.
            await d.Click("Link");
            Assert.Equal("app.desk.live", session.SlotOf(Control.Key(0))!.Display!.Action);

            // A key of an app that is gone says so instead of showing an error.
            var removed = session.Catalog.Preview(session.SlotOf(Control.Key(1)));
            Assert.Equal(removed, session.Catalog.Preview(new Slot { Action = "app.other.thing" }));
            Assert.NotEqual(removed, session.Catalog.Preview(new Slot { Action = "nonsense" }));
            session.Select(Control.Key(1));
            await d.Settle();

            await d.Click("ShelfMenus");
            await d.DragTo("Tile_AppList_desk/scenes", Control.Key(2));
            var menu = session.SlotOf(Control.Key(2))!.Menu!;
            Assert.Equal(("Scene Desk scenes", "app", "desk/scenes"), (menu, session.MenuOf(menu)!.Show, session.MenuOf(menu)!.Source));
            Assert.Null(session.FillingMenu); // the app fills it
            Assert.Null(d.Try<Button>("Tile_AppList_desk/scenes"));
            Assert.NotNull(d.Try<Button>("Tile_Menu_" + menu));
            d.Shot("shelf-app-menu.png");
            session.Undo(); // one step for the menu and the key
            Assert.Equal(["Toggl", "Songs"], session.Menus); // the ready-made ones
            Assert.Null(session.SlotOf(Control.Key(2)));
        });
    }

    [Fact]
    public Task The_shelf_fits_a_small_window()
    {
        var session = Session(Plain);
        return WithWindow(session, async d =>
        {
            d.Window.Width = 980;
            await d.Settle();
            var shelf = d.Find<Shelf>("Shelf");
            Assert.True(d.At(shelf, 1, 1).Y <= 620.5);
            var last = d.At(d.Window.FrameOf(Control.Button(2)), 1, 1);
            Assert.True(last.Y < d.At(shelf, 0, 0).Y, "the whole deck stays above the shelf");
            await d.DragTo("Tile_Action_system.text", Control.Key(5));
            Assert.Equal("system.text", session.SlotOf(Control.Key(5))!.Action);
            d.Shot("shelf-small.png");
        }, height: 620);
    }
}
