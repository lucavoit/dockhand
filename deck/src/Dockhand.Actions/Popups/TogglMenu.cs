using Dockhand.Actions.Toggl;
using Dockhand.Core.Actions;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Popups;

/// <summary>Pick a Toggl project, as a list or a dial. Starts on the running project.</summary>
public sealed class TogglMenu(TogglService toggl) : KnobMenu
{
    public const string List = "list", Dial = "dial";

    /// <summary>More circles than this would touch; the dial then turns to the next set.</summary>
    internal const int PerDial = 8;

    /// <summary>A project, or null for "Stop timer".</summary>
    private sealed record Item(TogglProject? Project)
    {
        public string Name => Project?.Name ?? "Stop timer";
        public SKColor Color { get; } = Project is null ? Theme.Error
            : SKColor.TryParse(Project.Color ?? "", out var c) ? c : Theme.Dim;
    }

    private List<Item> _items = [];
    private int _index;
    private bool _turned;

    public override bool Round => Look == Dial;
    public override SKSize Size => Round ? new(300, 300) : new(330, 286);

    internal string? Selected => Items is { Count: > 0 } items ? items[_index].Name : null;

    /// <summary>Fixed once there is something to show, so nothing moves under the user's hand.</summary>
    private List<Item> Items
    {
        get
        {
            if (_items.Count > 0 || Projects() is not { Count: > 0 } projects)
                return _items;
            _items = [.. projects.Select(p => new Item(p))];
            _index = Math.Max(0, _items.FindIndex(i => i.Project!.Id == toggl.Running?.ProjectId));
            if (toggl.Running is not null)
                _items.Add(new Item((TogglProject?)null));
            return _items;
        }
    }

    /// <summary>The projects picked in the profile, or all of them with the ones used today first.</summary>
    private IReadOnlyList<TogglProject> Projects()
    {
        if (Only.Count == 0)
            return toggl.RecentProjects;
        var picked = Only.Where(i => long.TryParse(i.Id, out _)).Select(i => (Item: i, Id: long.Parse(i.Id))).DistinctBy(i => i.Id);
        // Until Toggl has answered, the names from the profile do; the workspace is looked up on start.
        return toggl.Projects.Count == 0
            ? [.. picked.Select(i => new TogglProject(i.Id, 0, i.Item.Name, i.Item.Color, true))]
            : [.. picked.Select(i => toggl.Projects.GetValueOrDefault(i.Id)).OfType<TogglProject>().Where(p => p.Active)];
    }

    public override void Turn(int delta)
    {
        if (Items.Count == 0)
            return;
        _turned = true;
        _index = ((_index + delta) % _items.Count + _items.Count) % _items.Count;
    }

    public override Func<Task>? Choose(bool pressed)
    {
        // Running out of time without a turn only closes; a second press takes what is highlighted.
        if (Items.Count == 0 || !(_turned || pressed))
            return null;
        if (_items[_index].Project is not { } project)
            return () => toggl.SwitchAsync(null, null, null);
        return project.Id == toggl.Running?.ProjectId ? null : () => toggl.SwitchAsync(project.Id, project.WorkspaceId is 0 ? null : project.WorkspaceId, null);
    }

    public override void Draw(KeyCanvas canvas)
    {
        if (Items.Count == 0)
        {
            var y = Size.Height / 2;
            foreach (var line in canvas.Wrap(toggl.LastError ?? (Only.Count > 0 ? "The picked projects are archived or deleted" : "Loading projects…"), Size.Width - 90, 16, 3, FontWeight.SemiBold))
            {
                canvas.Text(line, Size.Width / 2, y, 16, Theme.Dim, FontWeight.SemiBold);
                y += 22;
            }
            return;
        }
        if (Round)
            DrawDial(canvas);
        else
            DrawList(canvas);
    }

    private string Note(Item item)
    {
        if (item.Project is not { } project)
            return "";
        if (project.Id == toggl.Running?.ProjectId)
            return "running";
        var today = toggl.Today(project.Id, DateTimeOffset.UtcNow);
        return today < TimeSpan.FromMinutes(1) ? "" : $"{(int)today.TotalHours}:{today.Minutes:00} today";
    }

    private void DrawList(KeyCanvas canvas)
    {
        const float left = 12, row = 44, selected = 54;
        var width = Size.Width - 2 * left;
        canvas.Text(toggl.Running is null ? "Start a project" : "Switch project", left + 8, 27, 13, Theme.Dim, align: SKTextAlign.Left);
        canvas.Text($"{_index + 1} of {_items.Count}", Size.Width - left - 8, 27, 13, Theme.Dim, align: SKTextAlign.Right);

        // The choice stays in the middle and the list moves. Short lists don't repeat.
        var around = Math.Min(2, (_items.Count - 1) / 2);
        var extra = _items.Count is 2 or 4 ? 1 : 0;
        for (var offset = -around; offset <= around + extra && offset <= 2; offset++)
        {
            var item = _items[((_index + offset) % _items.Count + _items.Count) % _items.Count];
            var middle = 40 + 2 * row + selected / 2 + offset switch { 0 => 0, < 0 => offset * row - 5, _ => offset * row + 5 };
            var alpha = Math.Abs(offset) switch { 0 => (byte)255, 1 => (byte)225, _ => (byte)125 };
            if (offset == 0)
            {
                canvas.RoundRect(left, middle - selected / 2, width, selected, 11, item.Color.WithAlpha(70));
                canvas.RoundRectOutline(left + 1, middle - selected / 2 + 1, width - 2, selected - 2, 10, 2, item.Color);
            }
            canvas.Circle(left + 19, middle, 7, item.Color.WithAlpha(alpha));
            var note = Note(item);
            var noteWidth = note.Length == 0 ? 0 : canvas.Measure(note, 13) + 12;
            var weight = offset == 0 ? FontWeight.SemiBold : FontWeight.Regular;
            canvas.Text(canvas.Fit(item.Name, width - 38 - 14 - noteWidth, 16, weight), left + 38, middle + 5.5f, 16,
                (offset == 0 ? Theme.Text : Theme.Dim).WithAlpha(alpha), weight, SKTextAlign.Left);
            if (note.Length > 0)
                canvas.Text(note, Size.Width - left - 14, middle + 4.5f, 13, Theme.Dim.WithAlpha(alpha), align: SKTextAlign.Right);
        }
    }

    private void DrawDial(KeyCanvas canvas)
    {
        var middle = Size.Width / 2;
        var first = _index / PerDial * PerDial;
        var count = Math.Min(PerDial, _items.Count - first);
        for (var i = 0; i < count; i++)
        {
            var item = _items[first + i];
            var chosen = first + i == _index;
            var angle = (i / (float)count * 360 - 90) * MathF.PI / 180;
            var (x, y) = (middle + 112 * MathF.Cos(angle), middle + 112 * MathF.Sin(angle));
            var color = chosen ? item.Color : KeyCanvas.Mix(new SKColor(0x10, 0x14, 0x1D), item.Color, 0.6f);
            if (chosen)
                canvas.Circle(x, y, 30, SKColors.White);
            canvas.Circle(x, y, chosen ? 27 : 23, color);
            var ink = color.Red * 0.3f + color.Green * 0.59f + color.Blue * 0.11f > 165 ? new SKColor(0x10, 0x14, 0x1D) : SKColors.White;
            canvas.Text(item.Project is null ? "■" : Initials(item.Name), x, y + (chosen ? 6 : 5), chosen ? 17 : 15, ink, FontWeight.Bold);
        }
        var current = _items[_index];
        var lines = canvas.Wrap(current.Name, 144, 17, 2, FontWeight.SemiBold);
        var note = Note(current);
        if (note.Length == 0 && _items.Count > PerDial)
            note = $"{_index + 1} of {_items.Count}";
        var top = middle + 6 - (lines.Count - 1) * 11 - (note.Length > 0 ? 9 : 0);
        foreach (var line in lines)
        {
            canvas.Text(canvas.Fit(line, 150, 17, FontWeight.SemiBold), middle, top, 17, Theme.Text, FontWeight.SemiBold);
            top += 22;
        }
        if (note.Length > 0)
            canvas.Text(note, middle, top - 1, 13, Theme.Dim);
    }

    /// <summary>"Web Shop" → "WS", "Admin" → "A": two letters tell more projects apart.</summary>
    internal static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_', '/', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        return words.Count == 0 ? "?" : string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
    }
}
