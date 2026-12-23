using Dockhand.Core.Configuration;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>Extra pads: pages with a shape of their own, whose keys have no screen and answer to a shortcut.</summary>
public sealed partial class EditorSession
{
    /// <summary>The shape of the page in view when it is a pad's, else null.</summary>
    public PadShape? PadShape => Document.Profile.Pages.GetValueOrDefault(Page)?.Pad;

    public bool OnPad => PadShape is not null;

    /// <summary>Whether a control shows a picture here: only the deck's keys do, not a pad's.</summary>
    public bool HasScreen(Control control) => control.HasDisplay && !OnPad;

    public string AddPad()
    {
        var name = Document.AddPad();
        SelectPage(name);
        return name;
    }

    public void SetPadShape(int rows, int columns, int knobs)
    {
        if (PadShape is not { } shape)
            return;
        Document.SetPadShape(Page, rows, columns, knobs);
        if ((Selected.Type == ControlType.Key && Selected.Index >= shape.KeyCount) || (Selected.Type == ControlType.Knob && Selected.Index >= shape.Knobs))
            Selected = Control.Key(0);
        Revision++;
        Changed?.Invoke();
    }

    /// <summary>Sets the shortcut the pad sends for a control: <paramref name="kind"/> is press, turnLeft or turnRight.</summary>
    public void SetChord(Control control, string kind, string? chord)
    {
        if (!OnPad)
            return;
        chord = string.IsNullOrWhiteSpace(chord) ? null : chord.Trim();
        var slot = SlotOf(control) is { } old ? Clone(old) : new Slot();
        var before = (slot.Chord, slot.TurnLeft, slot.TurnRight);
        switch (kind)
        {
            case InputBinding.TurnLeft: slot.TurnLeft = chord; break;
            case InputBinding.TurnRight: slot.TurnRight = chord; break;
            default: slot.Chord = chord; break;
        }
        if (before == (slot.Chord, slot.TurnLeft, slot.TurnRight))
            return;
        var empty = slot is { Action.Length: 0, Menu: null, Display: null, Chord: null, TurnLeft: null, TurnRight: null };
        Document.Set(Page, control, empty ? null : slot, $"chord {Page} {control} {kind}");
        Changed?.Invoke();
    }
}
