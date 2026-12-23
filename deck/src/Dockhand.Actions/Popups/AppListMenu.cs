using System.Text.Json.Nodes;
using Dockhand.Core.Actions;
using Dockhand.Core.Connect;
using Dockhand.Core.Rendering;

namespace Dockhand.Actions.Popups;

/// <summary>
/// A list a connected app serves (<c>PUT /v1/apps/{app}/lists/{name}</c>): projects, scenes,
/// devices. The knob turns through it and the pick is sent to the app as a <c>pick</c> event. The
/// list is the one the app had when the menu opened, and it stays the same while the menu is open.
/// </summary>
public sealed class AppListMenu(ConnectHub hub) : ChoiceMenu
{
    private List<Choice>? _choices;
    private List<ConnectChoice> _items = [];

    private (string App, string List)? Target =>
        Source?.Split('/', 2) is [{ Length: > 0 } app, { Length: > 0 } list] ? (app, list) : null;

    private string AppName => Target is { } t ? hub.Apps.FirstOrDefault(a => a.Id == t.App)?.Name ?? t.App : "";

    protected override string Heading => Target is { } t ? $"{AppName}: {t.List}" : Title;

    protected override string EmptyText => Target is not { } t ? "Pick an app and its list in this menu's settings"
        : hub.List(t.App, t.List) is { Count: 0 } ? "The list is empty"
        : !hub.IsOnline(t.App) && hub.LaunchOf(t.App) is null ? $"{AppName} is not running"
        : hub.List(t.App, t.List) is null ? $"{AppName} has no list '{t.List}'" : "Loading…";

    protected override IReadOnlyList<Choice> Choices
    {
        get
        {
            if (_choices is { Count: > 0 } || Target is not { } t || hub.List(t.App, t.List) is not { Count: > 0 } items)
                return _choices ?? [];
            _items = [.. items];
            _choices = [.. _items.Select(i => new Choice(i.Label ?? i.Value, Theme.Accent, () => "",
                i.Icon is { } icon ? (c, x, y, size) => c.Icon(icon, x, y, size, Theme.Accent) : null))];
            return _choices;
        }
    }

    protected override Func<Task>? Take(int index)
    {
        if (Target is not { } t)
            return null;
        var item = _items[index];
        var menu = Title;
        return async () =>
        {
            if (!await hub.EnsureOnlineAsync(t.App, TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException($"{AppName} is not running");
            hub.Pick(t.App, t.List, item, menu);
        };
    }
}
