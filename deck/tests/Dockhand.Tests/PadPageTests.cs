using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Dockhand.Core.Configuration;
using Dockhand.Editor;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>A pad is a page with a shape of its own: the model, the migration from PR 32's profiles, and the editor.</summary>
public sealed class PadPageTests : EditorWindowTests
{
    private const string Legacy = """
        { "pages": { "main": { "keys": [ null ] } },
          "pads": { "Keychron": { "keys": [
            { "chord": "F13", "action": "system.url", "settings": { "url": "https://example.com" } }, null,
            { "chord": "Ctrl+Alt+Shift+F2", "turnRight": "F14", "action": "system.url", "title": "Third" } ] } } }
        """;

    [Fact]
    public void A_profile_with_pads_of_the_first_kind_becomes_pad_pages_without_losing_keys()
    {
        var profile = ProfileJson.Parse(Legacy);
        Assert.Null(profile.Pads);
        var (name, page) = Assert.Single(profile.PadPages());
        Assert.Equal("Keychron", name);
        Assert.Equal((1, 3), (page.Pad!.Rows, page.Pad.Columns));
        Assert.Equal(3, page.Keys.Count);
        Assert.Equal(["F13", "Ctrl+Alt+Shift+F2", "F14"], profile.AllInputs().Select(i => i.Chord));
        Assert.Equal("Third", page.Keys[2]!.Title);
        Assert.Equal([InputBinding.PadBase, InputBinding.PadBase + 2, InputBinding.PadBase + 2], profile.AllInputs().Select(i => i.Index));

        // The deck itself never shows a pad.
        Assert.Equal("main", profile.FirstPage);

        // Saved again, it is a page and the old block is gone.
        var again = ProfileJson.Parse(System.Text.Json.JsonSerializer.Serialize(profile, ProfileJson.Options));
        Assert.Null(again.Pads);
        Assert.Equal(["F13", "Ctrl+Alt+Shift+F2", "F14"], again.AllInputs().Select(i => i.Chord));
    }

    [Fact]
    public void Knobs_of_a_pad_have_their_own_control_numbers()
    {
        var profile = ProfileJson.Parse("""
            { "pages": { "main": {} }, "defaultPage": "main" }
            """);
        profile.Pages["Pad"] = new Dockhand.Core.Configuration.Page
        {
            Pad = new PadShape { Rows = 4, Columns = 4, Knobs = 2 },
            Keys = [new Slot { Chord = "F13" }],
            Knobs = [null, new Slot { Chord = "F14", TurnLeft = "F15", TurnRight = "F16" }],
        };
        Assert.Equal(["F13", "F14", "F15", "F16"], profile.AllInputs().Select(i => i.Chord));
        Assert.Equal([InputBinding.PadControl(0, 0), InputBinding.PadControl(0, PadShape.KnobOffset + 1), InputBinding.PadControl(0, PadShape.KnobOffset + 1), InputBinding.PadControl(0, PadShape.KnobOffset + 1)],
            profile.AllInputs().Select(i => i.Index));
    }

    [Fact]
    public async Task A_four_by_four_pad_can_be_added_shaped_and_given_shortcuts()
    {
        using var session = Session(Plain);
        await WithWindow(session, async ui =>
        {
            await ui.Click("AddPad");
            Assert.True(session.OnPad);
            Assert.Equal((2, 3, 0), (session.PadShape!.Rows, session.PadShape.Columns, session.PadShape.Knobs));
            Assert.NotNull(ui.Try<Border>("PadKey5"));
            Assert.Null(ui.Try<Border>("PadKey6"));

            session.SetPadShape(4, 4, 2);
            await ui.Settle();
            Assert.NotNull(ui.Try<Border>("PadKey15"));
            Assert.NotNull(ui.Try<Border>("PadKnob1"));

            // A key gets its shortcut by Learn, and its action from a tile.
            session.Select(Control.Key(5));
            await ui.Settle();
            await ui.Click("Learn_press");
            ui.Window.KeyPress(Key.F13, RawInputModifiers.None, PhysicalKey.F13, null);
            await ui.Settle();
            Assert.Equal("F13", session.SlotOf(Control.Key(5))!.Chord);
            session.SetAction(Control.Key(5), "system.url");
            await ui.Settle();
            Assert.Equal("F13", session.SlotOf(Control.Key(5))!.Chord); // a new action keeps the pad key's shortcut

            // A knob has three shortcuts.
            session.Select(Control.Knob(1));
            await ui.Settle();
            foreach (var (kind, key) in new[] { ("turnLeft", Key.F14), ("turnRight", Key.F15) })
            {
                await ui.Click("Learn_" + kind);
                ui.Window.KeyPress(key, RawInputModifiers.None, key == Key.F14 ? PhysicalKey.F14 : PhysicalKey.F15, null);
                await ui.Settle();
            }
            Assert.Equal(("F14", "F15"), (session.SlotOf(Control.Knob(1))!.TurnLeft, session.SlotOf(Control.Knob(1))!.TurnRight));
            session.Select(Control.Key(5));
            await ui.Settle();
            session.SetTitle(Control.Key(5), "Mute");
            await ui.Settle();
            session.SetAction(Control.Key(10), "system.url");
            session.SetChord(Control.Key(10), "press", "F16");
            await ui.Settle();
            ui.Shot("pad-4x4.png");

            var profile = session.Document.Profile;
            Assert.Equal(["F13", "F16", "F14", "F15"], profile.AllInputs().Select(i => i.Chord));

            // Nothing of a pad shows up on the deck: not as a page of it, nor as a picture.
            Assert.Equal("main", profile.FirstPage);
            Assert.False(session.HasScreen(Control.Key(5)));

            // Back on the deck's own page, the Ajazz layout is as before.
            session.SelectPage("main");
            await ui.Settle();
            Assert.False(session.OnPad);
            Assert.Null(ui.Try<Border>("PadKey0"));
            Assert.True(session.HasScreen(Control.Key(0)));
            Assert.Contains(ui.Window.GetLogicalDescendants().OfType<Image>(), i => i.Width == 112);

            // Shrinking drops what no longer fits, and Undo brings it back.
            session.SelectPage(profile.PadPages().First().Key);
            session.SetPadShape(1, 1, 0);
            Assert.Null(session.SlotOf(Control.Key(10)));
            session.Undo();
            Assert.NotNull(session.SlotOf(Control.Key(10)));
        });
    }
}
