using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using Control = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>Holiday themes: when they come on by themselves, and their moving picture on the deck in the editor.</summary>
public sealed partial class EditorSession
{
    /// <summary>For tests: the date and time.</summary>
    internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    internal DateOnly Today => DateOnly.FromDateTime(Clock());

    internal HolidaySettings Holidays => Visuals.Holidays ?? new HolidaySettings();

    private (Holiday Holiday, DateOnly Day)? HolidayDue(bool ignoreSkip = false) =>
        Holiday.On(ignoreSkip && Holidays is { Skip: not null } h ? new HolidaySettings { Dates = h.Dates } : Holidays, Today);

    /// <summary>The holiday theme that is on by date, in place of the deck's own.</summary>
    internal string? HolidayOn => HolidayDue()?.Holiday.Name;

    /// <summary>The last day of the holiday that is on.</summary>
    internal DateOnly? HolidayUntil => HolidayDue() is { } due ? Holidays.DatesOf(due.Holiday).Around(due.Day).Until : null;

    /// <summary>What the deck shows when no holiday is on.</summary>
    internal string OwnThemeName => Themes.NameFor(Document.Profile, null);

    internal void SetHolidays(Action<HolidaySettings> change) => SetVisuals(v => change(v.Holidays ??= new HolidaySettings()));

    /// <summary>Sets when a holiday theme comes on. Turned off and with its usual days it takes no room in the profile.</summary>
    internal void SetDates(Holiday holiday, HolidayDates dates) => SetHolidays(h =>
    {
        if (dates.On && !h.DatesOf(holiday).On)
            h.Skip = null; // asked for now, so it may show right away
        var all = (h.Dates ?? []).Where(d => !Themes.Same(d.Key, holiday.Name)).ToDictionary();
        if (dates.On || dates.Before != holiday.Before || dates.After != holiday.After)
            all[holiday.Name] = dates;
        h.Dates = all.Count == 0 ? null : all;
    });

    // ---- the moving picture ----

    private SceneFace?[]? _sceneFaces;
    private string? _sceneKey;
    private double _poked = double.NegativeInfinity;

    /// <summary>True while a screen about themes is open and the page's theme moves. Elsewhere the editor shows a still picture, which costs nothing.</summary>
    internal bool SceneMoves => EditingDeckStyle && !OnPad && !OnSaver && ThemeScreen is DeckScreen.Themes or DeckScreen.EditTheme or DeckScreen.Dates
        && DeckStyle?.Scene is { Movement: not HolidaySettings.None };

    /// <summary>Shows what a press does, on every key.</summary>
    internal void Poke() => _poked = SceneFace.Now;

    /// <summary>A key at this moment, or null if nothing of it moves now.</summary>
    internal byte[]? SceneImage(int index)
    {
        var key = $"{Page}|{LookKey}|{GroupsKey}|" + string.Join('\u0002', Enumerable.Range(0, Keys).Select(i => SlotOf(Control.Key(i))?.Fingerprint));
        if (_sceneFaces is null || _sceneKey != key)
        {
            var style = DeckStyle;
            _sceneKey = key;
            _sceneFaces = [.. Enumerable.Range(0, Keys).Select(i => GroupCell(i) is null ? Catalog.OnScene(SlotOf(Control.Key(i)), style, Document.Profile, i, Keys) : null)];
        }
        if (_sceneFaces[index] is not { } face)
            return null;
        var now = SceneFace.Now;
        var poke = (now - _poked) / SceneFace.PokeSeconds;
        return KeyRenderer.RenderPreviewPng(face, now, poke is >= 0 and < 1 ? poke : -1);
    }
}
