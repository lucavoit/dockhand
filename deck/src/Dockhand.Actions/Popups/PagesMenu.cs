using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Popups;

/// <summary>The deck's pages, with their icons and colors. Starts on the one that shows.</summary>
public sealed class PagesMenu(IDeckPages pages) : ChoiceMenu
{
    private readonly string _current = pages.CurrentPage;
    private List<string> _names = [];
    private List<Choice>? _choices;

    protected override string EmptyText => "Every page is hidden in this menu";

    protected override IReadOnlyList<Choice> Choices
    {
        get
        {
            if (_choices is not null)
                return _choices;
            var picked = MenuPick.Arrange(Picks, [.. pages.Pages.Select(p => PageEntries.Of(p, pages.FindPage(p)))], e => e.Id).ToList();
            _names = [.. picked.Select(p => p.Entry.Id)];
            _choices = [.. picked.Select(p => new Choice(p.Label ?? p.Entry.Name, p.Entry.Color, () => IsCurrent(p.Entry.Id) ? "showing" : "",
                p.Entry.Icon.Length == 0 ? null : ActionFaces.IconOf(p.Entry.Icon, p.Entry.Color)))];
            Index = Math.Max(0, _names.FindIndex(IsCurrent));
            return _choices;
        }
    }

    protected override Func<Task>? Take(int index)
    {
        var name = _names[index];
        return IsCurrent(name) ? null : () =>
        {
            pages.GoToPage(name);
            return Task.CompletedTask;
        };
    }

    private bool IsCurrent(string name) => string.Equals(name, _current, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The pages of the deck, by name; those of extra pads never show on it.</summary>
public sealed class PageEntries : IMenuEntries
{
    internal const string Violet = "#a78bfa";

    public IReadOnlyList<MenuEntry> All(Profile profile) => [.. profile.Pages.Where(p => p.Value.Pad is null).Select(p => Of(p.Key, p.Value))];

    /// <summary>Without an icon, the menu shows a dot in the page's color.</summary>
    internal static MenuEntry Of(string name, Page? page) => new(name, name, page?.Icon ?? "",
        page?.Color is { Length: > 0 } color ? KeyCanvas.Color(color) : IconLibrary.KeyColor(page?.Icon) ?? KeyCanvas.Color(Violet));
}
