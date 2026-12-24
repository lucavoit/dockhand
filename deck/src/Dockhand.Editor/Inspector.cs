using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dockhand.Core.Actions;
using KeyCanvas = Dockhand.Core.Rendering.KeyCanvas;
using IconLibrary = Dockhand.Core.Rendering.IconLibrary;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;

namespace Dockhand.Editor;

/// <summary>Right-hand panel: the selected control's action, title and settings form.</summary>
internal sealed partial class Inspector : FormPanel
{
    private string? _shownFor;

    private readonly Action<Avalonia.Controls.Control, DragItem> _draggable;

    public Inspector(EditorSession session, Action<Avalonia.Controls.Control, DragItem> draggable) : base(session)
    {
        _draggable = draggable;
    }

    private string SelectionKey => $"{_session.OnSaver}|{_session.OnSaver && _session.SaverShows}|{(_session.OnSaver ? _session.TileOf(_session.Selected)?.Show : null)}|{_session.EditingDeckStyle}|{(_session.EditingDeckStyle ? _session.ScreenKey : null)}|{_session.Page}|{_session.PadShape?.Rows}x{_session.PadShape?.Columns}|{_session.Selected}|{_session.SelectedSlot?.Chord}|{_session.SelectedSlot?.TurnLeft}|{_session.SelectedSlot?.TurnRight}|{_session.SelectedSlot?.Action}|{_session.SelectedSlot?.Menu}|{_session.SelectedSlot?.Display?.Action}|{MenuKey}|{_session.Document.Pages.Count}|{_session.ActivePart}|{_session.Live}|{_session.Revision}|{_session.GroupsKey}|{_session.SelectedSlot?.Indicator}|{_session.Row}|{_session.ChoosingExtra}|{ExtraKey(_session.SelectedSlot?.Double)}|{ExtraKey(_session.SelectedSlot?.Long)}|{_session.SelectedSlot?.PressAtOnce}";

    private static string ExtraKey(ExtraPress? press) => press is null ? "" : $"{press.Action}/{press.Menu}";

    public void RebuildIfSelectionChanged()
    {
        if (_shownFor != SelectionKey)
            Rebuild();
        else
            foreach (var refresh in _heads)
                refresh();
    }

    protected override void Reload() => Rebuild();

    public void Rebuild()
    {
        _building = true;
        try
        {
            _shownFor = SelectionKey;
            _panel.Children.Clear();
            _rows.Clear();
            _heads.Clear();
            if (_session.EditingDeckStyle)
            {
                BuildDeckStyle();
                return;
            }
            if (_session.EditingMenu is { } editing && _session.MenuOf(editing) is { } edited)
            {
                BuildMenu(editing, edited);
                return;
            }
            if (_session.OnSaver)
            {
                BuildSaver();
                return;
            }
            var control = _session.Selected;
            var whole = _session.SelectedSlot;
            AddControlHeading(control, whole is not null, whole is { Action.Length: > 0 });
            BuildRows(control, whole);
            if (_session.OnPad)
                BuildPadShortcuts(control);
            BuildGroup(control);
        }
        finally
        {
            _building = false;
        }
    }

    /// <summary>The control's name, with what can be done to it as a whole.</summary>
    private void AddControlHeading(DeckControl control, bool used, bool acts)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, -6, 0) };
        row.Children.Add(new TextBlock { Text = Heading(control), FontSize = 22, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont, VerticalAlignment = VerticalAlignment.Center });
        if (used)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            if (acts)
            {
                var press = Ui.Button("Press now", "ghost", _session.Live ? "Runs this action on the deck" : "Start Dockhand to try this");
                press.Name = "PressNow";
                press.IsEnabled = _session.Live;
                press.Click += async (_, _) => await _session.PressAsync(control);
                buttons.Children.Add(press);
            }
            var clear = Ui.Button("Clear", "ghost", "Empties it. Undo brings it back.");
            clear.Name = "ClearControl";
            clear.Click += (_, _) => _session.Clear(control);
            buttons.Children.Add(clear);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
        }
        _panel.Children.Add(row);
    }

    /// <summary>A picture and what it is.</summary>
    private static Grid OneCard(Border picture, string name, string? about)
    {
        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(about))
            text.Children.Add(Note(about));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(picture);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    private static TextBlock Note(string text) => new() { Text = text, Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap };

    /// <summary>The settings of a picture that isn't the action's own.</summary>
    private void BuildPictureSettings(DeckControl control, Slot? slot)
    {
        if (control.Type != ControlType.Key || slot?.Display is not { Action.Length: > 0 } shown)
            return;
        // Only what can change the picture; how a shortcut is pressed can't.
        var fields = _session.Catalog.Fields(shown.Action).Where(f => !f.Advanced && f.Format != SettingFormat.Shortcut).OrderBy(f => f.IsLook).ToList();
        if (fields.Count == 0)
            return;
        var settings = Section(null, "What you leave empty is taken from the press settings, where they have the same option.");
        var editor = new SettingsEditor(fields, shown.Settings);
        foreach (var field in fields)
            settings.Children.Add(FieldEditor(editor, field, v => _session.SetDisplaySettings(control, v)));
    }
}
