using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>Key groups: neighbouring keys that show one picture together. Their presses stay per key.</summary>
public sealed partial class EditorSession
{
    /// <summary>The editor's deck is the 3 × 2 grid of the AKP03.</summary>
    public const int DeckColumns = 3, DeckRows = 2;

    private Page? CurrentPage => Document.Profile.Pages.GetValueOrDefault(Page);

    public (KeyGroup Group, int Column, int Row)? GroupCell(int key) => CurrentPage?.GroupOf(key, DeckColumns);

    /// <summary>A stand-in for a group of kind "app" in the editor: the name of the app's action on the first key (the app's live content only exists on the deck).</summary>
    private GroupAppFace? AppFaceOf(KeyGroup group)
    {
        if (group.Show != GroupOptions.AppKind || SlotOf(Control.Key(group.KeyAt(0, 0, DeckColumns))) is not { } slot)
            return null;
        var id = slot.Display?.Action is { Length: > 0 } shown ? shown : slot.Action;
        var registration = Catalog.Registry.Get(id);
        return id.Length == 0 ? null : new GroupAppFace(slot.Title ?? registration?.DisplayName ?? id, "\u2026", 0.6, null, null, null);
    }

    public KeyGroup? GroupOf(int key) => GroupCell(key)?.Group;

    /// <summary>Changes when a group is made, removed or reshaped, or changes kind: the inspector rebuilds then, not while text is typed.</summary>
    public string GroupsKey => CurrentPage?.Groups is { } groups ? string.Join(';', groups.Select(g => $"{g.Column},{g.Row},{g.Columns},{g.Rows},{g.Show},{g.Indicator}")) : "";

    /// <summary>True if a group of this size fits with <paramref name="key"/> as its top left key and takes no key of another group.</summary>
    public bool CanGroup(int key, int columns, int rows)
    {
        var (column, row) = (key % DeckColumns, key / DeckColumns);
        if (column + columns > DeckColumns || row + rows > DeckRows)
            return false;
        var wanted = new KeyGroup { Column = column, Row = row, Columns = columns, Rows = rows };
        return !(CurrentPage?.Groups ?? []).Any(g => g.Overlaps(wanted));
    }

    public void CreateGroup(int key, int columns, int rows)
    {
        if (!CanGroup(key, columns, rows))
            return;
        var group = new KeyGroup { Column = key % DeckColumns, Row = key / DeckColumns, Columns = columns, Rows = rows };
        Document.Edit(p => (p.Pages[Page].Groups ??= []).Add(group));
        Changed?.Invoke();
    }

    public void SetGroupOptions(KeyGroup group, JsonElement? values)
    {
        if (values is not { ValueKind: JsonValueKind.Object } v || v.Deserialize<GroupOptions>(ProfileJson.Options) is not { } options)
            return;
        var before = group.Fingerprint;
        Document.Edit(_ => group.CopyOptions(options));
        if (group.Fingerprint != before)
            Changed?.Invoke();
    }

    public void RemoveGroup(KeyGroup group)
    {
        Document.Edit(p =>
        {
            var page = p.Pages[Page];
            page.Groups?.Remove(group);
            if (page.Groups is { Count: 0 })
                page.Groups = null;
        });
        Changed?.Invoke();
    }

    /// <summary>Whether a key of a group names its action on the picture: null = as the group says.</summary>
    public void SetIndicator(Control control, string? mode)
    {
        if (SlotOf(control) is not { } slot || slot.Indicator == mode)
            return;
        slot.Indicator = mode;
        Document.Set(Page, control, slot, $"indicator {Page} {control}");
        Changed?.Invoke();
    }
}
