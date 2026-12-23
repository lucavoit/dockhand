using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Dockhand.Actions.Desktop;
using Dockhand.Editor;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>How the editor is used: recording shortcuts, folded options, the keyboard, the Deck panel.</summary>
public sealed class EditorUxTests : EditorWindowTests
{
    private static void Press(Driver d, Key key, RawInputModifiers modifiers = RawInputModifiers.None) => d.Window.KeyPress(key, modifiers, PhysicalKey.None, null);

    private const string Hotkey = """{ "startPage": "main", "pages": { "main": { "keys": [ { "action": "system.hotkey" } ] }, "work": {} } }""";

    [Fact]
    public Task A_shortcut_is_recorded_by_pressing_it()
    {
        var session = Session(Hotkey);
        string[] Keys() => session.SlotOf(Control.Key(0))!.Settings is { } s && s.TryGetProperty("keys", out var keys) ? [.. keys.EnumerateArray().Select(k => k.GetString()!)] : [];
        return WithWindow(session, async d =>
        {
            await d.Click("Record_0");
            Assert.True(d.Find<Border>("Recorder").IsFocused);
            d.Shot("ux-record.png");
            Press(d, Key.LeftCtrl, RawInputModifiers.Control);
            Assert.NotNull(d.Try<Border>("Recorder")); // waits for the key itself
            Press(d, Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift); // belongs to the shortcut, not to undo
            await d.Settle();
            Assert.Equal(["Ctrl+Shift+Z"], Keys());

            await d.Click("Record_1");
            Press(d, Key.Escape);
            await d.Settle();
            Assert.Null(d.Try<Border>("Recorder"));
            Assert.Equal(["Ctrl+Shift+Z"], Keys());

            // F13 isn't on this keyboard, so it is typed.
            await d.Click("Record_1");
            await d.Click("TypeShortcut");
            d.Find<TextBox>("TypedShortcut").Text = "Ctrl+Banana";
            await d.Click("UseTyped");
            Assert.Single(Keys());
            d.Find<TextBox>("TypedShortcut").Text = "F13";
            await d.Click("UseTyped");
            Assert.Equal(["Ctrl+Shift+Z", "F13"], Keys());
            await d.Click("RemoveShortcut_0");
            Assert.Equal(["F13"], Keys());
        });
    }

    [Fact]
    public Task Main_settings_come_first_and_rare_ones_are_folded()
    {
        var session = Session(Hotkey);
        return WithWindow(session, async d =>
        {
            Assert.Equal("From the press action", d.Find<TextBlock>("RowName_Picture").Text);
            Assert.False(d.Find<Button>("Fold_more").FindLogicalAncestorOfType<StackPanel>()!.Children[1].IsVisible);
            double Top(Avalonia.Controls.Control c) => d.At(c, 0, 0).Y;
            Assert.True(Top(d.Find<Button>("Record_0")) < Top(d.Find<TextBox>("Field_label")));
            Assert.True(Top(d.Find<TextBox>("Field_label")) < Top(d.Find<Button>("Fold_more")));

            await d.Click("Row_Picture");
            await d.Click("Fold_look");
            d.Shot("ux-folded.png");
            session.Select(Control.Key(1));
            session.Select(Control.Key(0));
            await d.Settle();
            await d.Click("Row_Picture");
            var look = d.Find<Button>("Fold_look").FindLogicalAncestorOfType<StackPanel>()!.Children[1];
            Assert.True(look.IsVisible); // stays open on the next key
            await d.Click("Fold_look");
            Assert.False(look.IsVisible);

            d.Find<ToggleSwitch>("Link").IsChecked = false;
            await d.Settle();
            Assert.NotEqual("From the press action", d.Find<TextBlock>("RowName_Picture").Text);
        });
    }

    [Fact]
    public Task The_shelf_offers_what_fits_and_remembers_what_was_used()
    {
        var session = Session(Hotkey);
        return WithWindow(session, async d =>
        {
            Assert.Null(d.Try<Button>("Tile_Action_media.volume"));
            Assert.Contains("more", (string)d.Find<Button>("ShelfMore").Content!);
            session.Select(Control.Knob(0));
            await d.Settle();
            Assert.NotNull(d.Try<Button>("Tile_Action_media.volume"));
            Assert.Null(d.Try<Button>("Tile_Action_info.clock"));
            await d.Click("Tile_Action_media.volume");
            session.Select(Control.Key(1));
            await d.Settle();
            await d.Click("Tile_Action_system.url");
            Assert.Equal(["system.url", "media.volume"], session.Recent);
            Assert.NotNull(d.Try<Button>("Recent_system.url"));
            Assert.Null(d.Try<Button>("Recent_media.volume")); // needs a knob
            d.Shot("ux-shelf.png");

            for (var i = 0; i < 5; i++)
                session.Assign(Control.Key(2), new[] { "system.text", "system.hotkey", "info.clock", "system.launch", "system.text" }[i], KeyPart.Both);
            Assert.Equal(["system.launch", "info.clock", "system.hotkey", "system.text"], session.Recent);
        });
    }

    [Fact]
    public Task The_deck_works_with_the_keyboard()
    {
        var session = Session(Hotkey);
        return WithWindow(session, async d =>
        {
            async Task Go(Key key, Control expected)
            {
                Press(d, key);
                await d.Settle();
                Assert.Equal(expected, session.Selected);
                Assert.True(d.Window.FrameOf(expected).IsFocused);
            }
            d.Window.FrameOf(Control.Key(0)).Focus(NavigationMethod.Tab);
            await d.Settle();
            Assert.Equal(Ui.Text, d.Window.FrameOf(Control.Key(0)).BorderBrush); // the ring shows where the keyboard is
            await Go(Key.Right, Control.Key(1));
            d.Shot("ux-keyboard.png");
            await Go(Key.Down, Control.Key(4));
            await Go(Key.Down, Control.Button(1));
            await Go(Key.Left, Control.Button(0));
            await Go(Key.Up, Control.Key(3));
            await Go(Key.Left, Control.Key(3)); // the edge
            await Go(Key.Up, Control.Key(0));
            Press(d, Key.Delete);
            await d.Settle();
            Assert.Null(session.SlotOf(Control.Key(0)));

            // Every control can be reached.
            var reached = new HashSet<Control> { Control.Key(0) };
            for (var open = new Queue<Control>(reached); open.TryDequeue(out var from);)
                foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down })
                {
                    session.Select(from);
                    d.Window.FrameOf(from).Focus();
                    Press(d, key);
                    if (reached.Add(session.Selected))
                        open.Enqueue(session.Selected);
                }
            Assert.Equal(12, reached.Count);
        });
    }

    [Fact]
    public Task The_deck_button_and_the_page_arrow_open_what_they_say()
    {
        var session = Session(Hotkey);
        return WithWindow(session, async d =>
        {
            await d.Click("DeckButton");
            Assert.True(session.EditingDeckStyle);
            d.Find<Slider>("Brightness").Value = 35;
            await d.Settle();
            Assert.Equal(35, session.Document.Profile.Brightness);
            Assert.False(d.Find<ToggleSwitch>("TryKeys").IsEnabled); // Dockhand isn't running
            session.TryKeys = true;
            Assert.False(d.Window.TestMode);
            await d.Click("CloseDeck");
            Assert.False(session.EditingDeckStyle);

            var arrows = d.Window.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == "PageMenu").ToList();
            Assert.Equal([true, false], arrows.Select(a => a.IsVisible));
            session.SelectPage("work");
            await d.Settle();
            Assert.Equal([false, true], arrows.Select(a => a.IsVisible));
        });
    }

    [Theory]
    [InlineData("github.com/luca", "https://github.com/luca")]
    [InlineData(" https://github.com ", "https://github.com")]
    [InlineData("localhost:3000", "http://localhost:3000")]
    [InlineData("example.com:8080/x", "https://example.com:8080/x")]
    [InlineData("mailto:me@example.com", "mailto:me@example.com")]
    [InlineData("", "")]
    public void Website_addresses_may_leave_out_https(string typed, string opened) => Assert.Equal(opened, WebsiteAction.Address(typed));

    [Fact]
    public void Help_text_is_readable()
    {
        static double Light(Color c)
        {
            static double Part(byte v) => v / 255.0 is var x && x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        foreach (var text in new[] { Ui.Faint, Ui.Dim })
            foreach (var back in new[] { Ui.Card, Ui.Raised })
                Assert.True((Light(((ISolidColorBrush)text).Color) + 0.05) / (Light(((ISolidColorBrush)back).Color) + 0.05) >= 4.5, $"{text} on {back}");
    }
}
