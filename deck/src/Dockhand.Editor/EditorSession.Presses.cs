using System.Text.Json;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>The rows of a control in the sidebar. One is open, and that is the one the shelf's tiles change.</summary>
public enum ControlRow { Picture, Press, Double, Long }

/// <summary>The open row, and what a double and a long press do.</summary>
public sealed partial class EditorSession
{
    private ControlRow _row = ControlRow.Press;

    /// <summary>The open row of the selected control.</summary>
    public ControlRow Row => _row switch
    {
        ControlRow.Picture when !HasScreen(Selected) => ControlRow.Press,
        ControlRow.Double or ControlRow.Long when SlotOf(Selected) is null => ControlRow.Press,
        _ => _row,
    };

    /// <summary>True while the open double or long press gets another action from the list in its row.</summary>
    public bool ChoosingExtra { get; private set; }

    /// <summary>True while the tiles go to a double or long press.</summary>
    public bool OnExtra => Row is ControlRow.Double or ControlRow.Long && !OnSaver && !EditingDeckStyle && EditingMenu is null;

    /// <summary>
    /// Opens a row. For a double or long press that isn't set yet this only shows what can be picked;
    /// the profile changes with the pick, so leaving again leaves nothing behind.
    /// </summary>
    public void OpenRow(ControlRow row, bool choose = false)
    {
        if (_row == row && ChoosingExtra == choose)
            return;
        (_row, ChoosingExtra) = (row, choose);
        Changed?.Invoke();
    }

    public ExtraPress? ExtraOf(Control control, ControlRow row) => row switch
    {
        ControlRow.Double => SlotOf(control)?.Double,
        ControlRow.Long => SlotOf(control)?.Long,
        _ => null,
    };

    /// <summary>What the control's action does by itself on a double and a long press, e.g. "Reset"; null for most.</summary>
    public string? OwnExtraOf(Control control) => SlotOf(control) is { Action.Length: > 0 } slot ? Catalog.OwnExtraPress(slot.Action) : null;

    /// <summary>Why an action can't be a double or long press, or null if it can.</summary>
    public string? WhyNotExtra(string actionId) => Catalog.Registry.Get(actionId) switch
    {
        null => "Not available",
        { Placement: ActionPlacement.Knob } => "Needs turning",
        { CanPress: false } => "Only shows something",
        _ => Catalog.ForMenus.Any(a => a.Id == actionId) ? null : "Needs a key of its own",
    };

    public bool AssignExtra(Control control, ControlRow row, string actionId)
    {
        if (WhyNotExtra(actionId) is not null || SlotOf(control) is null)
            return false;
        Used(actionId);
        var set = ExtraOf(control, row);
        // The same action again keeps its settings; the name and icon belonged to the old one.
        return PutExtra(control, row, set?.Action == actionId ? set : new ExtraPress { Action = actionId });
    }

    public bool SetExtraMenu(Control control, ControlRow row, string menu) =>
        SlotOf(control) is not null && MenuOf(menu) is not null && PutExtra(control, row, new ExtraPress { Menu = menu });

    public void RemoveExtra(Control control, ControlRow row)
    {
        PutExtra(control, row, null);
        if (control == Selected && _row == row)
            OpenRow(ControlRow.Press);
    }

    private bool PutExtra(Control control, ControlRow row, ExtraPress? press)
    {
        if (SlotOf(control) is not { } old || row is not (ControlRow.Double or ControlRow.Long))
            return false;
        ChoosingExtra = false;
        var slot = Clone(old);
        if (row == ControlRow.Double)
            slot.Double = press;
        else
            slot.Long = press;
        if (!slot.Extras.Any())
            (slot.PressAtOnce, slot.Marks) = (false, null); // they mean nothing without one
        return Put(control, slot);
    }

    /// <summary>Changes a double or long press in place. Edits of the same <paramref name="field"/> in quick succession are one undo step.</summary>
    private void EditExtra(Control control, ControlRow row, string field, Action<ExtraPress> edit)
    {
        if (SlotOf(control) is not { } slot || ExtraOf(control, row) is not { } press)
            return;
        var before = press.Fingerprint;
        edit(press);
        if (press.Fingerprint == before)
            return;
        Document.Set(Page, control, slot, $"{row} {field} {Page} {control}");
        Changed?.Invoke();
    }

    public void SetExtraSettings(Control control, ControlRow row, JsonElement? settings) => EditExtra(control, row, "settings", p =>
    {
        if (!Same(p.Settings, settings))
            p.Settings = settings;
    });

    /// <summary>The name, color and icon shown when it runs, from the sidebar's form; empty = the action's own.</summary>
    public void SetExtraFace(Control control, ControlRow row, JsonElement? values) => EditExtra(control, row, "face", p =>
    {
        var face = values?.Deserialize<ExtraPress>(ProfileJson.Options);
        (p.Label, p.Color, p.Icon) = (face?.Label, face?.Color, face?.Icon);
    });

    /// <summary>Whether the normal press runs without waiting for a second press or a release.</summary>
    public void SetPressAtOnce(Control control, bool atOnce)
    {
        if (SlotOf(control) is not { } slot || slot.PressAtOnce == atOnce)
            return;
        slot.PressAtOnce = atOnce;
        Document.Set(Page, control, slot);
        Changed?.Invoke();
    }

    /// <summary>Whether this key wears the marks; the same as the deck's setting is not written down.</summary>
    public void SetMarks(Control control, bool marks)
    {
        if (SlotOf(control) is not { } slot)
            return;
        var usual = GroupCell(control.Index) is null && Presses.Marks;
        slot.Marks = marks == usual ? null : marks;
        Document.Set(Page, control, slot);
        Changed?.Invoke();
    }

    /// <summary>Timing and signs of double and long presses.</summary>
    public PressSettings Presses => Document.Profile.Presses ?? new PressSettings();

    public void SetPresses(PressSettings presses)
    {
        if (presses == Presses)
            return;
        Document.Edit(p => p.Presses = presses == new PressSettings() ? null : presses);
        Changed?.Invoke();
    }

    private Task _inputs = Task.CompletedTask;

    /// <summary>Touches or lets go of a control on the running deck. In order: a release must never overtake its press.</summary>
    public Task TouchAsync(Control control, bool down)
    {
        async Task Send(Task before)
        {
            await before;
            await _client.SendAsync(new DeckRequest("input", Control: Name(control.Type), Index: control.Index, Kind: down ? "down" : "up"));
        }
        return _inputs = Send(_inputs);
    }
}
