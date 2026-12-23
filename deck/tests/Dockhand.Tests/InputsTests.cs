using Avalonia.Input;
using Dockhand.Core.Configuration;
using Dockhand.Device;
using Dockhand.Editor;

namespace Dockhand.Tests;

/// <summary>Extra pads and knobs that send shortcuts and act as deck controls.</summary>
public sealed class InputsTests
{
    [Fact]
    public void A_press_is_down_then_up_on_the_deck_control()
    {
        var events = new InputBinding { Chord = "F13", Control = "key", Index = 2 }.Events().ToList();
        Assert.Equal([new InputEvent(Control.Key(2), InputKind.Down), new InputEvent(Control.Key(2), InputKind.Up)], events);
    }

    [Theory]
    [InlineData(InputBinding.TurnLeft, -1)]
    [InlineData(InputBinding.TurnRight, 1)]
    public void A_knob_turn_is_one_step(string kind, int delta)
    {
        var events = new InputBinding { Chord = "Ctrl+Alt+Shift+F1", Control = "knob", Index = 1, Kind = kind }.Events().ToList();
        Assert.Equal([new InputEvent(Control.Knob(1), InputKind.Turn, delta)], events);
    }

    [Theory]
    [InlineData("key", 0, "press", "F13", true)]
    [InlineData("knob", 0, "turnRight", "F14", true)]
    [InlineData("key", 0, "turnLeft", "F13", false)]   // only knobs turn
    [InlineData("key", -1, "press", "F13", false)]
    [InlineData("slider", 0, "press", "F13", false)]
    [InlineData("key", 0, "press", "", false)]
    [InlineData("key", 0, "wiggle", "F13", false)]
    public void Only_sensible_entries_are_valid(string control, int index, string kind, string chord, bool valid) =>
        Assert.Equal(valid, new InputBinding { Chord = chord, Control = control, Index = index, Kind = kind }.IsValid);

    [Fact]
    public void Inputs_round_trip_and_are_left_out_when_empty()
    {
        var empty = System.Text.Json.JsonSerializer.Serialize(new Profile(), ProfileJson.Options);
        Assert.DoesNotContain("inputs", empty);

        var profile = new Profile { Inputs = [new InputBinding { Chord = "Ctrl+Alt+Shift+F12", Control = "knob", Index = 1, Kind = "turnLeft" }] };
        var back = ProfileJson.Parse(System.Text.Json.JsonSerializer.Serialize(profile, ProfileJson.Options));
        var input = Assert.Single(back.Inputs!);
        Assert.Equal(("Ctrl+Alt+Shift+F12", "knob", 1, "turnLeft"), (input.Chord, input.Control, input.Index, input.Kind));
    }

#pragma warning disable CA1416 // pure parsing, no Win32 call
    [Theory]
    [InlineData("F13", 0, 0x7C)]
    [InlineData("F24", 0, 0x87)]
    [InlineData("Ctrl+Alt+Shift+F12", 0x7, 0x7B)]
    [InlineData("Ctrl+1", 0x2, 0x31)]
    public void Pad_shortcuts_parse(string text, int mods, int key) =>
        Assert.Equal((mods, key), Dockhand.Host.Tray.TrayIcon.ParseHotkey(text, allowBareFunctionKey: true));

    [Theory]
    [InlineData("F12")]    // a real key that other apps use
    [InlineData("A")]
    [InlineData("Ctrl+Alt")]
    public void Pad_shortcuts_need_a_modifier_unless_they_are_f13_to_f24(string text) =>
        Assert.Null(Dockhand.Host.Tray.TrayIcon.ParseHotkey(text, allowBareFunctionKey: true));
#pragma warning restore CA1416

    [Theory]
    [InlineData(Key.F12, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, "Ctrl+Alt+Shift+F12")]
    [InlineData(Key.F13, KeyModifiers.None, "F13")]
    [InlineData(Key.D5, KeyModifiers.Control, "Ctrl+5")]
    [InlineData(Key.K, KeyModifiers.Meta, "Win+K")]
    [InlineData(Key.VolumeUp, KeyModifiers.None, "VolumeUp")]
    [InlineData(Key.LeftCtrl, KeyModifiers.Control, null)]
    [InlineData(Key.LeftShift, KeyModifiers.Shift, null)]
    public void Learning_writes_the_shortcut_down(Key key, KeyModifiers mods, string? expected) =>
        Assert.Equal(expected, ChordCapture.Format(key, mods));

    [Fact]
    public void Captured_shortcuts_are_ones_the_parser_reads_back()
    {
        foreach (var key in new[] { Key.F1, Key.F24, Key.A, Key.Z, Key.D0, Key.Enter, Key.PageDown, Key.MediaPlayPause, Key.VolumeMute })
        {
            var text = ChordCapture.Format(key, KeyModifiers.Control)!;
            Assert.NotEmpty(Dockhand.Actions.Desktop.WindowsInput.ParseChord(text));
        }
    }
}
