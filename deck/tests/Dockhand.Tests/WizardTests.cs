#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Dockhand.Core.Configuration;
using Dockhand.Editor;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>The getting-started wizard, driven in the real editor window without a dock.</summary>
public sealed class WizardTests : EditorWindowTests
{
    private EditorSession First(string profile = Plain)
    {
        var session = Session(profile);
        Directory.CreateDirectory(session.Paths.DataDirectory);
        File.WriteAllText(session.Paths.FirstRunPath, "");
        return session;
    }

    private static Task Next(Driver d) => d.Click("WizardNext");

    private static async Task Next(Driver d, int times)
    {
        for (var i = 0; i < times; i++)
            await Next(d);
    }

    private static Wizard? Open(Driver d) => d.Try<Wizard>("Wizard") ?? Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(d.Window).OfType<Wizard>().SingleOrDefault();

    [Fact]
    public void Only_the_very_first_start_leaves_the_mark()
    {
        var dir = Path.Combine(Path.GetTempPath(), "deck-first-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var example = Path.Combine(AppContext.BaseDirectory, "profile.example.json");
            var paths = new DeckPaths(Path.Combine(dir, "profile.json"), Path.Combine(dir, "data"));
            Assert.True(FirstRun.Seed(paths, example));
            Assert.True(FirstRun.IsPending(paths));
            FirstRun.Done(paths);
            Assert.False(FirstRun.Seed(paths, example));
            Assert.False(FirstRun.IsPending(paths));

            // Someone who updates has a profile already.
            var updated = new DeckPaths(Path.Combine(dir, "profile.json"), Path.Combine(dir, "other"));
            Assert.False(FirstRun.Seed(updated, example));
            Assert.False(FirstRun.IsPending(updated));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public Task Without_the_mark_it_stays_closed() => WithWindow(Session(Plain), d =>
    {
        Assert.Null(Open(d));
        return Task.CompletedTask;
    });

    [Fact]
    public void Starter_layouts_use_known_actions_and_leave_a_key_free()
    {
        using var catalog = new ActionCatalogView();
        foreach (var layout in StarterLayout.All)
        {
            var page = layout.Page;
            Assert.True(page.Keys.Count < 6, layout.Name);
            Assert.NotSame(page, layout.Page);
            foreach (var (list, of) in new[] { (page.Keys, (Func<int, Control>)Control.Key), (page.Buttons, Control.Button), (page.Knobs, Control.Knob) })
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is { } slot)
                        Assert.Contains(catalog.For(of(i)), r => r.Id == slot.Action);
                }
            }
        }
    }

    [Fact]
    public async Task First_run_without_a_dock_from_start_to_finish()
    {
        var session = First();
        await WithWindow(session, async d =>
        {
            Assert.NotNull(Open(d));
            d.Shot("wizard-1-welcome.png");
            await Next(d);
            Assert.Equal("Continue without a dock", d.Find<Button>("WizardNext").Content);
            Assert.NotNull(d.Try<Button>("WizardStart")); // nothing runs here
            d.Shot("wizard-2-no-dock.png");
            await Next(d);
            d.Shot("wizard-3-layout.png");
            Assert.Null(d.Try<Button>("WizardCard_keep"));
            await d.Click("WizardCard_system");
            await Next(d);
            Assert.Equal(["main"], session.Document.Pages);
            Assert.Equal("audio.mute", session.SlotOf(Control.Key(0))!.Action);

            // Nothing happens beside the glowing key; on it, the tile stays there.
            Assert.False(d.Find<Button>("WizardNext").IsEnabled);
            var tile = d.At(d.Find<Button>("WizardTile_system.launch"));
            void Drag(Point to, bool drop = true)
            {
                d.Window.MouseMove(tile);
                d.Window.MouseDown(tile, MouseButton.Left);
                d.Window.MouseMove(tile + new Vector(-20, 0));
                d.Window.MouseMove(to);
                if (drop)
                    d.Window.MouseUp(to, MouseButton.Left);
            }
            Drag(new Point(5, 5));
            await d.Settle();
            Assert.Null(session.SlotOf(Control.Key(5)));
            var target = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(Open(d)!).OfType<Avalonia.Controls.Primitives.UniformGrid>().Last();
            var key = d.At(target.Children[5]);
            Drag(key, drop: false);
            await d.Settle();
            d.Shot("wizard-4-drag.png");
            d.Window.MouseUp(key, MouseButton.Left);
            await d.Settle();
            Assert.Equal("system.launch", session.SlotOf(Control.Key(5))!.Action);
            Assert.True(d.Find<Button>("WizardNext").IsEnabled);
            d.Shot("wizard-4-placed.png");

            await Next(d);
            d.Shot("wizard-5-screen.png");
            await Next(d);
            d.Shot("wizard-6-ask.png");
            await d.Click("WizardCard_yes");
            d.Window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None); // would be gone from the keyboard
            await d.Settle();
            Assert.Contains("keyboard needs", d.Find<TextBlock>("WizardHeard").Text);
            d.Window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Alt); // opens the on-screen deck
            await d.Settle();
            Assert.Contains("in use", d.Find<TextBlock>("WizardHeard").Text);
            d.Window.KeyPressQwerty(PhysicalKey.F12, RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift);
            await d.Settle();
            Assert.Contains("Ctrl+Alt+Shift+F12", d.Find<TextBlock>("WizardHeard").Text);
            d.Shot("wizard-6-pad.png");
            await d.Click("WizardPad3");
            await Next(d);
            var (_, pad) = Assert.Single(session.Document.Profile.PadPages());
            Assert.Equal((3, 3), (pad.Pad!.Rows, pad.Pad.Columns));
            Assert.Equal("Ctrl+Alt+Shift+F12", pad.Keys[0]!.Chord);
            d.Shot("wizard-7-done.png");

            await Next(d);
            Assert.Null(Open(d));
            Assert.False(session.IsFirstRun);
            Assert.Equal("main", session.Page);
            d.Shot("wizard-after.png");
        });
    }

    [Fact]
    public Task Going_back_replaces_what_was_chosen() => WithWindow(First(), async d =>
    {
        var profile = () => d.Session.Document.Profile;
        await Next(d, 3);
        await d.Click("WizardTile_audio.mute"); // a click places it too
        await Next(d, 2);
        await d.Click("WizardCard_yes");
        await Next(d);
        Assert.Single(profile().PadPages());
        await d.Click("WizardBack");
        await d.Click("WizardNoPad");
        await Next(d);
        Assert.Empty(profile().PadPages());
        for (var i = 0; i < 4; i++)
            await d.Click("WizardBack");
        await d.Click("WizardCard_empty");
        await Next(d);
        Assert.Equal(["main"], d.Session.Document.Pages);
        Assert.Empty(profile().Pages["main"].Keys);
    });

    [Fact]
    public Task Skipping_changes_nothing_and_ends_the_first_run() => WithWindow(First(), async d =>
    {
        await Next(d, 2);
        await d.Click("WizardSkip");
        Assert.Null(Open(d));
        Assert.False(d.Session.IsFirstRun);
        Assert.False(d.Session.Document.CanUndo);
    });

    [Fact]
    public Task Opened_again_it_keeps_your_pages() => WithWindow(Session(Plain), async d =>
    {
        await d.Click("HelpButton");
        await Next(d, 2);
        d.Shot("wizard-again.png");
        await Next(d); // "Keep mine" is chosen
        Assert.False(d.Session.Document.CanUndo);
        await d.Click("WizardBack");
        await d.Click("WizardCard_time");
        await Next(d);
        Assert.Equal(["main", "Time and media"], d.Session.Document.Pages);
        Assert.Equal("system.url", d.Session.Document.Get("main", Control.Key(0))!.Action);
        Assert.Equal("main", d.Session.HomePage);
        await d.Click("WizardBack");
        await d.Click("WizardCard_keep");
        await Next(d);
        Assert.Equal(["main"], d.Session.Document.Pages);
    });

    [Fact]
    public Task A_full_page_has_nothing_to_practise_on() => WithWindow(
        Session("""{ "pages": { "main": { "keys": [ {"action":"info.clock"},{"action":"info.clock"},{"action":"info.clock"},{"action":"info.clock"},{"action":"info.clock"},{"action":"info.clock"} ] } } }"""), async d =>
    {
        await d.Click("HelpButton");
        await Next(d, 3);
        Assert.True(d.Find<Button>("WizardNext").IsEnabled);
        Assert.Null(d.Try<Button>("WizardTile_audio.mute"));
    });
}
