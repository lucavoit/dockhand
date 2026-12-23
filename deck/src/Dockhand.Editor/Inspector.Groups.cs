using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>
/// The "Group" section of a key: merge it with neighbours into one display, and set what the group shows.
/// Self-contained: it only needs <see cref="Inspector.BuildGroup"/> called for a display key.
/// </summary>
internal sealed partial class Inspector
{
    private static readonly (string Mode, string Label)[] IndicatorModes =
        [(GroupLayouts.Off, "Off"), (GroupLayouts.IconOnly, "Icon"), (GroupLayouts.TextOnly, "Text"), (GroupLayouts.Both, "Icon and text")];

    private void BuildGroup(DeckControl control)
    {
        if (control.Type != ControlType.Key || _session.OnPad)
            return;
        if (_session.GroupOf(control.Index) is not { } group)
        {
            BuildNewGroup(control);
            return;
        }

        var (columns, rows) = (group.Columns, group.Rows);
        var card = Section($"Group of {group.Count} keys ({columns} \u00D7 {rows})",
            "These keys show one picture together. Each key still does its own action.");
        var fields = SettingsSchema.ForSettings(typeof(GroupOptions));
        var editor = new SettingsEditor(fields, JsonSerializer.SerializeToElement<GroupOptions>(group, ProfileJson.Options));
        foreach (var field in fields)
        {
            if (field.Key == "text" && group.Show != GroupOptions.TextKind || field.Key == "image" && group.Show != GroupOptions.ImageKind)
                continue;
            card.Children.Add(FieldEditor(editor, field, v => _session.SetGroupOptions(group, v)));
        }

        var fitting = GroupLayouts.For(group.Show, columns, rows).Select(l => l.Label).ToList();
        if (fitting.Count > 0)
            card.Children.Add(new TextBlock
            {
                Text = $"Layouts made for {columns} \u00D7 {rows}: {string.Join(", ", fitting)}.",
                Foreground = MainWindow.Faint, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            });

        if (_session.SelectedSlot is { } slot && (slot.Action.Length > 0 || slot.Menu is not null))
        {
            var items = new List<string> { $"Same as the group ({Label(group.Indicator)})" };
            items.AddRange(IndicatorModes.Select(m => m.Label));
            var combo = new ComboBox
            {
                ItemsSource = items,
                SelectedIndex = slot.Indicator is null ? 0 : 1 + Array.FindIndex(IndicatorModes, m => m.Mode == slot.Indicator),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            combo.SelectionChanged += (_, _) =>
            {
                if (!_building)
                    _session.SetIndicator(control, combo.SelectedIndex <= 0 ? null : IndicatorModes[combo.SelectedIndex - 1].Mode);
            };
            card.Children.Add(Field("Indicator on this key", combo, "Names this key's action on the group's picture."));
        }

        var ungroup = Ui.Button("Ungroup", "ghost", "Show the keys on their own again. Their actions stay.");
        ungroup.Click += (_, _) => _session.RemoveGroup(group);
        card.Children.Add(ungroup);

        static string Label(string mode) => IndicatorModes.First(m => m.Mode == mode).Label.ToLowerInvariant();
    }

    private void BuildNewGroup(DeckControl control)
    {
        var card = Section("Group keys", "Merge this key with its neighbours (to the right and below) into one bigger display. Each key keeps its own action.");
        var sizes = new (int Columns, int Rows, string Label)[] { (2, 1, "2 wide"), (3, 1, "3 wide"), (1, 2, "2 tall"), (2, 2, "2 \u00D7 2"), (3, 2, "All six") };
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (columns, rows, label) in sizes)
        {
            var fits = _session.CanGroup(control.Index, columns, rows);
            var button = Ui.Button(label, "ghost", fits ? "Merge this key with its neighbours" : "Doesn't fit from this key: select the top left key of the group");
            button.IsEnabled = fits;
            button.Margin = new Thickness(0, 0, 8, 8);
            button.Click += (_, _) => _session.CreateGroup(control.Index, columns, rows);
            row.Children.Add(button);
        }
        card.Children.Add(row);
    }
}
