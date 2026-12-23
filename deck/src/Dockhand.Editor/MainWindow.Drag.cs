using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dockhand.Core.Actions;
using Dockhand.Device;
using Control = Avalonia.Controls.Control;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>Dragging tiles out of the shelf: onto a control, or into the menu open in the sidebar.</summary>
public sealed partial class MainWindow
{
    private readonly DispatcherTimer _edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private DragItem? _item;
    private Control? _itemSource;
    private Point _itemAt;
    private bool _itemMoved;
    private bool _itemDropped;
    private (DeckControl Control, KeyPart Part)? _itemTarget;
    private int _itemEntry = -1;
    private ControlRow? _itemRow;

    /// <summary>Lets the pointer pick <paramref name="source"/> up. A button's click still works, but not after a drag.</summary>
    private void MakeDraggable(Control source, DragItem item)
    {
        source.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var point = e.GetCurrentPoint(this);
            if (point.Properties.IsLeftButtonPressed)
                (_item, _itemSource, _itemAt, _itemMoved) = (item, source, point.Position, false);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        source.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_item == item)
                DragItemTo(e.GetPosition(this));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        source.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            if (!EndItemDrag(drop: true))
                return;
            _itemDropped = true; // the button's click follows right now, if the pointer is still over it
            Dispatcher.UIThread.Post(() => _itemDropped = false);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        source.AddHandler(PointerCaptureLostEvent, (_, _) =>
        {
            if (_itemSource == source)
                EndItemDrag(drop: false);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void DragItemTo(Point at)
    {
        var moved = at - _itemAt;
        if (!_itemMoved)
        {
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 8)
                return;
            _itemMoved = true;
            _edgeScroll.Start();
        }
        _itemAt = at;
        ShowItemDrag();
    }

    /// <summary>Draws the dragged tile and where it would land.</summary>
    private void ShowItemDrag()
    {
        var (item, at) = (_item!, _itemAt);
        (_itemTarget, _itemEntry, _itemRow) = (null, -1, null);
        _dragLayer.Children.Clear();

        if ((item.Kind == DragKind.Entry || (_session.FillingMenu is not null && item.Kind == DragKind.Action))
            && _inspector.EntrySlotAt(at, this) is { } place)
        {
            _itemEntry = place.Index;
            if (place.Line is { } line)
                AddToDragLayer(new Border { Width = line.Width, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Ui.Amber, Name = "InsertLine" }, line.X, line.Y - 1.5);
        }
        else if (item.Kind != DragKind.Entry && ControlAt(at) is { } over)
        {
            var (parts, no) = PartsOf(item, over.Control);
            var index = Math.Clamp((int)((at.Y - over.Area.Y) / over.Area.Height * parts.Count), 0, parts.Count - 1);
            if (no is null)
                _itemTarget = (over.Control, parts[index].Part);
            ShowZones(over.Control, over.Area, [.. parts.Select(p => p.Text)], no is null ? index : -1);
        }
        else if (item.Kind is DragKind.Action or DragKind.Menu && _inspector.RowAt(at, this) is { } onRow)
        {
            var no = item.Kind == DragKind.Menu ? onRow.Row == ControlRow.Picture ? "A menu goes on a press" : null
                : onRow.Row is ControlRow.Double or ControlRow.Long ? _session.WhyNotExtra(item.Id)
                : _session.WhyNot(item.Id, _session.Selected, onRow.Row == ControlRow.Picture ? KeyPart.Picture : KeyPart.Both);
            _itemRow = no is null ? onRow.Row : null;
            var frame = new Border
            {
                Name = "RowTarget", Width = onRow.Area.Width, Height = onRow.Area.Height, CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(2), BorderBrush = no is null ? Ui.Amber : Ui.Line, Background = no is null ? Ui.AmberSoft : Brush.Parse("#B3121722"),
                Child = no is null ? null : new TextBlock { Text = no, Foreground = Ui.Text, FontWeight = FontWeight.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            AddToDragLayer(frame, onRow.Area.X, onRow.Area.Y);
        }

        var image = _itemSource?.GetVisualDescendants().OfType<Image>().FirstOrDefault()?.Source;
        Control ghost = image is null
            ? new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(9), Background = Ui.Amber, Opacity = 0.85 }
            : new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(8), ClipToBounds = true, Opacity = 0.85, Child = new Image { Source = image, Stretch = Stretch.Uniform } };
        // Below the pointer, so that it doesn't hide the words on the key.
        AddToDragLayer(ghost, at.X + 22, at.Y + 16);
        RefreshSelection();
    }

    private void AddToDragLayer(Control control, double x, double y)
    {
        Canvas.SetLeft(control, x);
        Canvas.SetTop(control, y);
        _dragLayer.Children.Add(control);
    }

    /// <summary>What dropping on a control can change there, from top to bottom; or why nothing.</summary>
    private (IReadOnlyList<(KeyPart Part, string Text)> Parts, string? No) PartsOf(DragItem item, DeckControl control)
    {
        if (item.Kind == DragKind.Saver)
            return _session.HasScreen(control) ? ([(KeyPart.Picture, "Show here")], null) : ([(KeyPart.Picture, "No screen here")], "No screen here");
        if (item.Kind != DragKind.Action)
            return ([(KeyPart.Press, "Open with press")], null);
        if (_session.WhyNot(item.Id, control) is { } no)
            return ([(KeyPart.Both, no)], no);
        if (!_session.HasScreen(control))
            return ([(KeyPart.Both, "Put here")], null);
        if (_session.Catalog.Registry.Get(item.Id) is { CanPress: false })
            return ([(KeyPart.Picture, "Display only")], null);
        return ([(KeyPart.Picture, "Display"), (KeyPart.Both, "Both"), (KeyPart.Press, "Press")], null);
    }

    private (DeckControl Control, Rect Area)? ControlAt(Point at)
    {
        foreach (var (control, frame) in _controls)
        {
            if (AreaOf(frame) is { } area && area.Contains(at))
                return (control, area);
        }
        return null;
    }

    private Rect? AreaOf(Control control) =>
        control.TranslatePoint(default, this) is { } start && control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), this) is { } end
            ? new Rect(start, end) : null;

    private void ShowZones(DeckControl control, Rect area, string[] texts, int active)
    {
        static TextBlock Text(string text, bool on) => new()
        {
            Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = on ? Ui.OnAmber : Ui.Text, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        if (!_session.HasScreen(control))
        {
            // Too small for words: they go above it.
            var pill = new Border { Width = 124, Height = 26, CornerRadius = new CornerRadius(13), Background = active >= 0 ? Ui.Amber : Ui.Raised, Child = Text(texts[0], active >= 0), Name = "DropZones" };
            AddToDragLayer(pill, area.Center.X - 62, area.Y - 32);
            return;
        }
        var rows = new Grid { RowDefinitions = new RowDefinitions(string.Join(',', texts.Select(_ => "*"))) };
        for (var i = 0; i < texts.Length; i++)
        {
            var row = new Border { Background = i == active ? Ui.Amber : Brush.Parse("#F2121722"), Child = Text(texts[i], i == active), Margin = new Thickness(0, i == 0 ? 0 : 1, 0, 0) };
            Grid.SetRow(row, i);
            rows.Children.Add(row);
        }
        AddToDragLayer(new Border { Width = area.Width, Height = area.Height, CornerRadius = new CornerRadius(14), ClipToBounds = true, Child = rows, Name = "DropZones" }, area.X, area.Y);
    }

    /// <summary>Ends a press or drag of a tile. Returns true if it was a drag, so it must not count as a click.</summary>
    private bool EndItemDrag(bool drop)
    {
        var (item, moved, target, entry, row) = (_item, _itemMoved, _itemTarget, _itemEntry, _itemRow);
        (_item, _itemSource, _itemMoved, _itemTarget, _itemEntry, _itemRow) = (null, null, false, null, -1, null);
        if (!moved)
            return false;
        _edgeScroll.Stop();
        _dragLayer.Children.Clear();
        RefreshSelection();
        // Afterwards: dropping rebuilds the list the pointer event still runs in.
        if (drop && item is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (row is { } on)
                    DropOnRow(item, on);
                else
                    Drop(item, target, entry);
            });
        return true;
    }

    private void DropOnRow(DragItem item, ControlRow row)
    {
        var control = _session.Selected;
        _session.OpenRow(row);
        switch (row, item.Kind)
        {
            case (ControlRow.Double or ControlRow.Long, DragKind.Menu): _session.SetExtraMenu(control, row, item.Id); break;
            case (ControlRow.Double or ControlRow.Long, _): _session.AssignExtra(control, row, item.Id); break;
            case (_, DragKind.Menu): _session.SetMenu(control, item.Id); break;
            default: _session.Assign(control, item.Id, _session.ActivePart); break;
        }
    }

    private void Drop(DragItem item, (DeckControl Control, KeyPart Part)? target, int entry)
    {
        if (entry >= 0 && (item.Kind == DragKind.Entry || _session.FillingMenu is not null))
        {
            if (item.Kind == DragKind.Entry)
                _inspector.MoveEntry(item.Index, entry);
            else if (!_inspector.AddEntry(entry, item.Id))
                _shelf.Note("This one needs a key of its own.");
            return;
        }
        if (target is not var (control, part))
            return;
        switch (item.Kind)
        {
            case DragKind.Action:
                _session.Assign(control, item.Id, part);
                _session.Select(control);
                if (_session.HasScreen(control) && part != KeyPart.Both)
                    _session.OpenRow(part == KeyPart.Picture ? ControlRow.Picture : ControlRow.Press);
                break;
            case DragKind.Menu:
                _session.SetMenu(control, item.Id);
                _session.Select(control);
                break;
            case DragKind.Saver:
                _session.SetTileKind(control, item.Id);
                _session.Select(control);
                break;
            case DragKind.AppList:
                _session.AddAppMenu(item.Id, control);
                break;
            case DragKind.NewMenu:
                _session.AddMenu(control);
                break;
        }
    }

    /// <summary>A click on a tile: uses it on the selected control or in the open menu, or opens the menu.</summary>
    private void Pick(DragItem item)
    {
        if (_itemDropped)
            return; // the end of a drag, not a click
        switch (item.Kind)
        {
            case DragKind.Action when _session.FillingMenu is not null:
                _inspector.AddEntry(int.MaxValue, item.Id);
                break;
            case DragKind.Action when _session.OnExtra:
                if (_session.WhyNotExtra(item.Id) is { } not)
                    _shelf.Note($"{not}, so it can't be a double or long press.");
                else
                    _session.AssignExtra(_session.Selected, _session.Row, item.Id);
                break;
            case DragKind.Menu when _session.OnExtra && (_session.ChoosingExtra || _session.ExtraOf(_session.Selected, _session.Row) is null):
                _session.SetExtraMenu(_session.Selected, _session.Row, item.Id);
                break;
            case DragKind.Action:
                var (control, part) = (_session.Selected, _session.ActivePart);
                if (_session.WhyNot(item.Id, control, part) is { } no)
                {
                    _shelf.Note($"{no}. Drag it onto one.");
                    return;
                }
                if (_session.EditingDeckStyle || _session.EditingMenu is not null)
                    _session.Select(control);
                _session.Assign(control, item.Id, part);
                break;
            case DragKind.Menu:
                _session.EditMenu(item.Id);
                break;
            case DragKind.Saver:
                _session.SetTileKind(_session.Selected, item.Id);
                if (_session.EditingDeckStyle)
                    _session.Select(_session.Selected);
                break;
            case DragKind.AppList:
                _session.AddAppMenu(item.Id);
                break;
            case DragKind.NewMenu:
                _session.AddMenu();
                break;
        }
    }

    /// <summary>Scrolls a long menu while a tile is held near its top or bottom edge.</summary>
    private void ScrollAtEdge()
    {
        if (_item is null || !_itemMoved || (_session.FillingMenu is null && _item.Kind != DragKind.Entry) || AreaOf(_inspector) is not { } area || _itemAt.X < area.X)
            return;
        const double edge = 44;
        var by = _itemAt.Y < area.Y + edge ? -12 : _itemAt.Y > area.Bottom - edge && _itemAt.Y < area.Bottom + edge ? 12 : 0;
        if (by != 0 && _inspector.ScrollBy(by))
            ShowItemDrag();
    }
}
