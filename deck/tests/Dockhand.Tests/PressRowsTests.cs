#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Dockhand.Core.Configuration;
using Dockhand.Editor;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>The sidebar's list: display, press, double press, long press.</summary>
public sealed class PressRowsTests : EditorWindowTests
{
    private const string Profile = """
        { "startPage": "main", "pages": { "main": {
            "keys": [ { "action": "system.hotkey", "settings": { "keys": ["Ctrl+Shift+M"], "label": "Mute", "icon": "mic" } }, { "action": "info.timer" },
                      { "action": "system.url", "double": { "menu": "Songs" }, "long": { "action": "deck.page", "settings": { "page": "work" } } } ],
            "buttons": [ { "action": "deck.page", "double": { "action": "system.screenshot" }, "long": { "action": "system.text" } } ],
            "knobs": [ { "action": "media.volume" } ] }, "work": {} } }
        """;

    [Fact]
    public Task A_double_press_is_added_changed_and_removed()
    {
        var session = Session(Profile);
        return WithWindow(session, async d =>
        {
            Slot Now() => session.SlotOf(Control.Key(0))!;
            string Name(string row) => d.Find<TextBlock>("RowName_" + row).Text!;
            Assert.Equal(("From the press action", "Hotkey"), (Name("Picture"), Name("Press")));
            Assert.Contains("Display", Texts(d.Find<Button>("Row_Picture")));
            Assert.Contains("Color", Texts(d.Find<StackPanel>("OpenRow")));
            Assert.Equal("Ctrl+Shift+M", d.Find<TextBlock>("RowDetail_Press").Text);
            Assert.Null(d.Try<Button>("Row_Double")); // only a press to begin with
            d.Shot("press-list.png");

            // Opening the row changes nothing yet; it explains and offers.
            await d.Click("Add_Double");
            Assert.False(session.Document.Dirty);
            Assert.Contains("within 0.3 s", Texts(d.Find<Border>("HowItWorks")));
            Assert.Null(d.Try<Button>("Tile_Action_info.clock")); // the tiles below fit it too
            Assert.Null(d.Try<Button>("Tile_Action_info.timer"));
            d.Shot("press-add-double.png");
            await d.Click("RemoveExtra");
            Assert.False(session.Document.Dirty);
            Assert.NotNull(d.Try<Button>("Add_Double"));

            await d.Click("Add_Double");
            await d.Click("Pick_system.url");
            Assert.Equal(("system.hotkey", "system.url"), (Now().Action, Now().Double!.Action));
            Assert.Equal("Mute", Now().Settings!.Value.GetProperty("label").GetString());
            d.Find<TextBox>("Field_path").Text = "https://example.com";
            await d.Settle();
            Assert.Equal("https://example.com", d.Find<TextBlock>("RowDetail_Double").Text); // the row's line follows
            await d.Click("Fold_extra");
            d.Find<TextBox>("Field_label").Text = "Board";
            await d.Settle();
            Assert.Equal(("Board", "Board"), (Now().Double!.Label, Name("Double")));
            d.Shot("press-double-set.png");

            // A tile below changes the open row, and only that.
            await d.Click("ChangeExtra");
            await d.Click("Tile_Action_system.text");
            Assert.Equal(("system.hotkey", "system.text", null), (Now().Action, Now().Double!.Action, Now().Double!.Label));

            await d.Click("Row_Press");
            d.Find<ToggleSwitch>("PressAtOnce").IsChecked = true;
            await d.Settle();
            Assert.True(Now().PressAtOnce);
            await d.Click("Row_Double");
            await d.Click("RemoveExtra");
            Assert.Null(Now().Double);
            Assert.False(Now().PressAtOnce);
            Assert.Null(d.Try<ToggleSwitch>("PressAtOnce"));
            session.Undo();
            await d.Settle();
            Assert.Equal("system.text", Now().Double!.Action);
            Assert.True(Now().PressAtOnce);
        });
    }

    [Fact]
    public Task Tiles_are_dragged_onto_a_row()
    {
        var session = Session(Profile);
        return WithWindow(session, async d =>
        {
            Slot Now() => session.SlotOf(Control.Key(0))!;
            await d.Drag("Tile_Action_system.url", d.At(d.Find<Button>("Add_Long")));
            Assert.Equal(("system.hotkey", "system.url"), (Now().Action, Now().Long!.Action));
            Assert.Equal(ControlRow.Long, session.Row);

            session.OpenRow(ControlRow.Press);
            await d.Settle();
            var place = d.At(d.Find<Button>("Row_Long"));
            await d.Click("ShelfMore");
            d.Hold("Tile_Action_media.volume", place);
            Assert.NotNull(d.Try<Border>("RowTarget"));
            d.Window.MouseUp(place, MouseButton.Left);
            await d.Settle();
            Assert.Equal("system.url", Now().Long!.Action); // a knob's action can't be held

            await d.Drag("Tile_Action_info.clock", d.At(d.Find<Button>("Row_Picture")));
            Assert.Equal(("system.hotkey", "info.clock"), (Now().Action, Now().Display!.Action));
            await d.Click("ShelfMenus");
            await d.Drag("Tile_Menu_Songs", d.At(d.Find<Button>("Row_Long")));
            Assert.Equal("Songs", Now().Long!.Menu);
        });
    }

    [Fact]
    public Task Other_controls_and_the_deck_settings()
    {
        var session = Session(Profile);
        return WithWindow(session, async d =>
        {
            session.Select(Control.Key(1)); // the timer resets by itself, so both rows are there
            await d.Settle();
            Assert.Equal(("Reset", "Reset"), (d.Find<TextBlock>("RowName_Double").Text, d.Find<TextBlock>("RowName_Long").Text));
            await d.Click("Row_Long");
            d.Shot("press-timer.png");

            session.Select(Control.Key(2));
            await d.Settle();
            Assert.Equal("Opens Songs", d.Find<TextBlock>("RowName_Double").Text);
            Assert.Equal("work", d.Find<TextBlock>("RowDetail_Long").Text);
            await d.Click("Row_Picture");
            var with = session.KeyImage(2);
            d.Find<ToggleSwitch>("ShowMarks").IsChecked = false;
            await d.Settle();
            Assert.False(session.SlotOf(Control.Key(2))!.Marks);
            Assert.NotEqual(with, session.KeyImage(2));
            d.Find<ToggleSwitch>("ShowMarks").IsChecked = true;
            await d.Settle();
            Assert.Null(session.SlotOf(Control.Key(2))!.Marks);

            session.Select(Control.Button(0));
            await d.Settle();
            Assert.Null(d.Try<Button>("Row_Picture")); // no screen
            Assert.Null(d.Try<Border>("Field_icon"));
            Assert.DoesNotContain("The text on the key", Texts(d.Find<StackPanel>("OpenRow")));
            Assert.Contains("under the control", Texts(d.Find<StackPanel>("OpenRow")));
            Assert.DoesNotContain("Color", Texts(d.Find<StackPanel>("OpenRow")));
            d.Shot("press-button.png");
            Assert.NotNull(d.Try<Button>("Row_Double"));
            session.Select(Control.Knob(1));
            await d.Settle();
            Assert.Null(d.Try<Button>("Add_Double")); // nothing on it yet

            await d.Click("DeckButton");
            await d.Click("OpenPresses");
            d.Find<Slider>("DoubleMs").Value = 400;
            d.Find<ToggleSwitch>("PressProgress").IsChecked = false;
            await d.Settle();
            Assert.Equal(new PressSettings { DoubleMs = 400, Progress = false }, session.Document.Profile.Presses);
            d.Shot("press-deck.png");
            d.Find<Slider>("DoubleMs").Value = 300;
            d.Find<ToggleSwitch>("PressProgress").IsChecked = true;
            await d.Settle();
            Assert.Null(session.Document.Profile.Presses); // the usual values aren't written down
        });
    }

    [Fact]
    public void Extra_presses_follow_the_key_and_what_they_point_at()
    {
        using var session = Session(Profile);
        var key = Control.Key(2);
        session.RenamePage("start");
        session.SelectPage("work");
        session.RenamePage("desk");
        session.SelectPage("start");
        Assert.Equal("desk", session.SlotOf(key)!.Long!.Settings!.Value.GetProperty("page").GetString());
        session.RenameMenu("Songs", "Music");
        session.CloseMenu();
        Assert.Equal("Music", session.SlotOf(key)!.Double!.Menu);

        var mine = session.AddMenu();
        session.CloseMenu();
        Assert.True(session.SetExtraMenu(key, ControlRow.Double, mine));
        Assert.Contains(("start", key), session.Document.OpenersOf(mine));
        session.DeleteMenu(mine);
        Assert.Null(session.SlotOf(key)!.Double);
        Assert.NotNull(session.SlotOf(key)!.Long);

        // Another action or a copy keeps them.
        session.Assign(key, "system.text", KeyPart.Both);
        session.Copy(key);
        session.Paste(Control.Button(2));
        Assert.Equal("deck.page", session.SlotOf(Control.Button(2))!.Long!.Action);

        foreach (var (id, why) in new[] { ("media.volume", "Needs turning"), ("info.clock", "Only shows something"), ("info.timer", "Needs a key of its own"), ("system.text", null) })
            Assert.Equal(why, session.WhyNotExtra(id));
        Assert.False(session.AssignExtra(Control.Key(5), ControlRow.Double, "system.text")); // nothing to press there yet
    }

    private static string Texts(Avalonia.Controls.Control inside) =>
        string.Join(' ', Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(inside).OfType<TextBlock>().Select(t => t.Text));
}
