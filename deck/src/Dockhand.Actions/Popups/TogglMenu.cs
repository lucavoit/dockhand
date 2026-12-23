using Dockhand.Actions.Toggl;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Actions.Popups;

/// <summary>Pick a Toggl project. Starts on the running one.</summary>
public sealed class TogglMenu(TogglService toggl) : ChoiceMenu
{
    private List<Choice> _choices = [];
    private List<TogglProject> _projects = []; // "Stop timer" may follow as one more choice

    protected override string Heading => toggl.Running is null ? "Start a project" : "Switch project";

    protected override string EmptyText =>
        toggl.LastError ?? (Picks.Count > 0 && toggl.Projects.Count > 0 ? "The picked projects are hidden, archived or deleted" : "Loading projects…");

    protected override IReadOnlyList<Choice> Choices
    {
        get
        {
            if (_choices.Count > 0 || Projects() is not { Count: > 0 } projects)
                return _choices;
            _projects = [.. projects];
            _choices = [.. projects.Select(p => new Choice(Picks.FirstOrDefault(i => i.Id == p.Id.ToString())?.Label is { Length: > 0 } own ? own : p.Name, SKColor.TryParse(p.Color ?? "", out var c) ? c : Theme.Dim, () => Note(p)))];
            Index = Math.Max(0, _projects.FindIndex(p => p.Id == toggl.Running?.ProjectId));
            if (toggl.Running is not null)
                _choices.Add(new Choice("Stop timer", Theme.Error, () => "", Mark: "■"));
            return _choices;
        }
    }

    /// <summary>The projects picked in the profile, or all of them with the ones used today first.</summary>
    private IReadOnlyList<TogglProject> Projects()
    {
        if (Picks.Count == 0 || Others)
            return [.. MenuPick.Arrange(Picks, toggl.RecentProjects, p => p.Id.ToString()).Select(p => p.Entry)];
        var picked = Picks.Where(i => !i.Hidden && long.TryParse(i.Id, out _)).Select(i => (Item: i, Id: long.Parse(i.Id))).DistinctBy(i => i.Id);
        // Until Toggl has answered, the names from the profile do; the workspace is looked up on start.
        return toggl.Projects.Count == 0
            ? [.. picked.Select(i => new TogglProject(i.Id, 0, i.Item.Name, i.Item.Color, true))]
            : [.. picked.Select(i => toggl.Projects.GetValueOrDefault(i.Id)).OfType<TogglProject>().Where(p => p.Active)];
    }

    protected override Func<Task>? Take(int index)
    {
        if (index >= _projects.Count)
            return () => toggl.SwitchAsync(null, null, null);
        var project = _projects[index];
        return project.Id == toggl.Running?.ProjectId ? null : () => toggl.SwitchAsync(project.Id, project.WorkspaceId is 0 ? null : project.WorkspaceId, null);
    }

    private string Note(TogglProject project)
    {
        if (project.Id == toggl.Running?.ProjectId)
            return "running";
        var today = toggl.Today(project.Id, DateTimeOffset.UtcNow);
        return today < TimeSpan.FromMinutes(1) ? "" : $"{(int)today.TotalHours}:{today.Minutes:00} today";
    }
}
