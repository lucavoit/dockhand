using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>The screens under Deck. Each is short and leads back to the one before.</summary>
internal enum DeckScreen { Main, Themes, EditTheme, AddTheme, Dates, DayNight, Live, Motion, Sizes, Presses }

/// <summary>Themes: which one the deck and each page use, and changing them.</summary>
public sealed partial class EditorSession
{
    private readonly Stack<DeckScreen> _screens = new([DeckScreen.Main]);

    internal DeckScreen ThemeScreen => _screens.Peek();

    /// <summary>What decides which form the Deck panel shows. A theme's colours don't: their form stays open while they change.</summary>
    internal string ScreenKey => $"{ThemeScreen}|{ThemePage}|{PreviewNight}|{(ThemeScreen == DeckScreen.Themes ? LookKey : null)}";

    /// <summary>The page whose theme is chosen or edited; null = the whole deck's.</summary>
    internal string? ThemePage { get; private set; }

    /// <summary>While a theme is edited: whether the deck in the editor shows the night colours. null = as it is now.</summary>
    internal bool? PreviewNight { get; private set; }

    private void ShowScreen(DeckScreen screen)
    {
        _screens.Clear();
        _screens.Push(DeckScreen.Main);
        if (screen != DeckScreen.Main)
            _screens.Push(screen);
        (ThemePage, PreviewNight) = (null, null);
    }

    private void LeaveDeckStyle()
    {
        EditingDeckStyle = false;
        ShowScreen(DeckScreen.Main);
    }

    internal void OpenScreen(DeckScreen screen)
    {
        if (screen == DeckScreen.EditTheme)
            PreviewNight = Night;
        _screens.Push(screen);
        Changed?.Invoke();
    }

    /// <summary>One screen back.</summary>
    internal void CloseScreen()
    {
        if (_screens.Count > 1)
            _screens.Pop();
        PreviewNight = null;
        if (ThemeScreen == DeckScreen.Main)
            ThemePage = null;
        Changed?.Invoke();
    }

    /// <summary>Chooses and edits the theme of one page, or of the whole deck with null. The page comes into view.</summary>
    internal void SetThemePage(string? page)
    {
        ThemePage = page;
        if (page is not null && page != Page)
            SelectPage(page);
        else
            Changed?.Invoke();
    }

    internal void ShowNight(bool night)
    {
        PreviewNight = night;
        Changed?.Invoke();
    }

    // ---- what is in use ----

    internal bool Night => PreviewNight ?? (Visuals.Theme ?? new ThemeSettings()).NightAt(DateTime.Now, DeckRuntime.ReadWindowsIsDark);

    /// <summary>What every key of this page starts from.</summary>
    internal KeyStyle? DeckStyle => Themes.StyleOf(Document.Profile, Page, Night, HolidayOn);

    internal KeyStyle? SaverStyle => Themes.SaverStyle(Document.Profile, Night, HolidayOn);

    /// <summary>Changes when keys could look different.</summary>
    internal string LookKey => $"{Themes.KeyOf(Document.Profile)}|{Themes.NameFor(Document.Profile, Page, HolidayOn)}|{Night}";

    /// <summary>The theme that the Deck panel is about.</summary>
    internal string ThemeName => Themes.NameFor(Document.Profile, ThemePage, HolidayOn);

    internal DeckTheme Theme => Themes.Find(Document.Profile, ThemeName)!;

    /// <summary>The page's own theme, or null if it shows the deck's.</summary>
    internal string? ThemeOf(string page) =>
        Themes.All(Document.Profile).Select(t => t.Name).FirstOrDefault(n => Themes.Same(n, Document.Profile.Pages.GetValueOrDefault(page)?.Theme));

    /// <summary>Pages of the deck, which can have a theme. Pads have no screens.</summary>
    internal IReadOnlyList<string> DeckPages => [.. Document.Profile.Pages.Where(p => p.Value.Pad is null).Select(p => p.Key)];

    // ---- changes ----

    /// <summary>A short message at the bottom of the window. With <c>true</c> it offers to undo the last edit.</summary>
    internal event Action<string, bool>? Notice;

    internal void Say(string text) => Notice?.Invoke(text, false);

    private void EditThemes(Action<Profile> change, string? notice = null, string? mergeKey = null)
    {
        Document.Edit(change, mergeKey);
        Changed?.Invoke();
        if (notice is not null)
            Notice?.Invoke(notice, true);
    }

    private static void Use(Profile profile, string? page, string? name)
    {
        if (page is null)
            profile.Theme = name;
        else if (profile.Pages.GetValueOrDefault(page) is { } p)
            p.Theme = name;
    }

    /// <summary>Puts a theme on the deck, or on the page chosen. null lets the page follow the deck.</summary>
    internal void UseTheme(string? name)
    {
        if (ThemePage is null && name is not null && HolidayDue(ignoreSkip: true) is { } due && (HolidayOn is not null || Themes.Same(name, due.Holiday.Name)))
        {
            // A holiday is on by date. Choosing another theme sends it away for this year, choosing it brings it back.
            if (Themes.Same(name, HolidayOn))
                return;
            var back = Themes.Same(name, due.Holiday.Name);
            EditThemes(p =>
            {
                p.Visuals!.Holidays!.Skip = back ? null : HolidayDue()!.Value.Day;
                if (!back)
                    p.Theme = name;
            });
            return;
        }
        if (name == (ThemePage is null ? Document.Profile.Theme : ThemeOf(ThemePage)) || (name is null && ThemePage is null))
            return;
        EditThemes(p => Use(p, ThemePage, name));
    }

    /// <summary>
    /// Changes the theme in use. The built-in ones stay as they are: changing one makes a copy and puts
    /// that in its place, in one step for Undo.
    /// </summary>
    internal void EditTheme(Func<DeckTheme, DeckTheme> change)
    {
        var (name, theme) = (ThemeName, Theme);
        if (theme.Scene is not null)
            return; // its colours belong to its picture
        var changed = change(theme);
        if (changed == theme)
            return;
        changed = changed with { AsBefore = false };
        if (!Themes.IsBuiltIn(name))
        {
            EditThemes(p => p.Themes[name] = changed, mergeKey: "theme " + name);
            return;
        }
        var copy = Themes.NewName(Document.Profile, $"My {name.ToLowerInvariant()}");
        EditThemes(p =>
        {
            p.Themes[copy] = changed;
            Use(p, ThemePage is { } page && ThemeOf(page) is not null ? page : null, copy);
        }, $"Saved as {copy}. {name} is unchanged.", "theme " + copy);
    }

    /// <summary>Adds a theme, uses it, and opens it.</summary>
    internal void AddTheme(string name, DeckTheme theme)
    {
        name = Themes.NewName(Document.Profile, name);
        if (ThemeScreen == DeckScreen.AddTheme)
            _screens.Pop();
        EditThemes(p =>
        {
            p.Themes[name] = theme;
            Use(p, ThemePage, name);
        }, $"{name} added");
        OpenScreen(DeckScreen.EditTheme);
    }

    /// <summary>False if the name is empty or taken.</summary>
    internal bool RenameTheme(string to)
    {
        var from = ThemeName;
        to = to.Trim();
        if (to == from)
            return true;
        if (Themes.IsBuiltIn(from) || to.Length == 0 || Themes.Clean(to) != to || (!Themes.Same(from, to) && Themes.Find(Document.Profile, to) is not null))
            return false;
        EditThemes(p =>
        {
            p.Themes = new Dictionary<string, DeckTheme>(p.Themes.Select(t => KeyValuePair.Create(Themes.Same(t.Key, from) ? to : t.Key, t.Value)), StringComparer.OrdinalIgnoreCase);
            Replace(p, from, to);
        }, mergeKey: "theme name");
        return true;
    }

    /// <summary>Deletes the theme in use. What used it falls back: a page to the deck's theme, the deck to Modern.</summary>
    internal void DeleteTheme()
    {
        var name = ThemeName;
        if (Themes.IsBuiltIn(name))
            return;
        _screens.Pop();
        PreviewNight = null;
        EditThemes(p =>
        {
            foreach (var key in p.Themes.Keys.Where(k => Themes.Same(k, name)).ToList())
                p.Themes.Remove(key);
            Replace(p, name, null);
        }, $"{name} deleted");
    }

    private static void Replace(Profile profile, string from, string? to)
    {
        if (Themes.Same(profile.Theme, from))
            profile.Theme = to ?? Themes.BuiltIn[0].Name;
        foreach (var page in profile.Pages.Values.Where(p => Themes.Same(p.Theme, from)))
            page.Theme = to;
    }

    internal void SetSizes(int text, int icons)
    {
        var style = text == 100 && icons == 100 ? null : new KeyStyle { TextSize = text == 100 ? null : text, IconSize = icons == 100 ? null : icons };
        if (Slot.StyleKey(style) != Slot.StyleKey(Document.Profile.Style))
            EditThemes(p => p.Style = style, mergeKey: "sizes");
    }

    // ---- keys with a look of their own ----

    private static IEnumerable<Slot> WithOwnLook(Profile profile) =>
        profile.Pages.Values.SelectMany(p => p.Keys).OfType<Slot>().Where(s => s.Style is { IsEmpty: false });

    internal int OwnLooks => WithOwnLook(Document.Profile).Count();

    /// <summary>Has one key, or every key, follow the theme again.</summary>
    internal void ResetLooks(Control? only = null)
    {
        Revision++;
        EditThemes(p =>
        {
            foreach (var slot in only is { } control ? [p.Pages[Page].Get(control)!] : WithOwnLook(p).ToList())
                slot.Style = null;
        }, only is null ? "All keys follow the theme" : "This key follows the theme");
    }

    // ---- pictures of themes ----

    private readonly Dictionary<string, byte[]> _themePictures = [];

    /// <summary>This page's keys in a theme, as one PNG. Kept until the keys or the theme change.</summary>
    internal byte[] ThemePicture(DeckTheme theme, bool night)
    {
        var onPad = Document.Profile.Pages.GetValueOrDefault(Page)?.Pad is not null;
        var (columns, rows) = Keys <= 6 ? (3, 2) : (5, 3);
        var slots = Enumerable.Range(0, columns * rows).Select(i => onPad ? Document.Get(Document.Profile.FirstPage, Control.Key(i)) : SlotOf(Control.Key(i))).ToList();
        var key = string.Join('\u0002', slots.Select(s => s?.Fingerprint).Append(GroupsKey).Append(Slot.StyleKey(Document.Profile.Style)).Append(DeckTheme.KeyOf(theme)).Append(theme.Scene is null ? null : Visuals.Holidays?.Font).Append($"{night}|{Visuals.LiveStates}"));
        if (_themePictures.TryGetValue(key, out var known))
            return known;
        const int cell = 96, gap = 10;
        var style = Themes.StyleOf(Document.Profile, theme, night);
        using var surface = SKSurface.Create(new SKImageInfo(columns * (cell + gap) - gap, rows * (cell + gap) - gap));
        surface.Canvas.Clear(SKColors.Transparent);
        for (var i = 0; i < slots.Count; i++)
        {
            using var picture = SKImage.FromEncodedData(onPad ? Catalog.Preview(slots[i], style, Document.Profile, i, slots.Count) : KeyPicture(i, style));
            var place = SKRect.Create(i % columns * (cell + gap), i / columns * (cell + gap), cell, cell);
            surface.Canvas.Save();
            using (var corners = new SKRoundRect(place, 14))
                surface.Canvas.ClipRoundRect(corners, antialias: true);
            surface.Canvas.DrawImage(picture, place, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            surface.Canvas.Restore();
        }
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (_themePictures.Count >= 100)
            _themePictures.Clear();
        return _themePictures[key] = data.ToArray();
    }
}
