using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Editor;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>Themes: what they do to keys, what older profiles become, and what is read from files.</summary>
public sealed class ThemeTests
{
    private static SKColor C(string hex) => KeyCanvas.Color(hex);

    private static byte[] Draw(KeyStyle? style) => KeyRenderer.RenderPreviewPng(c =>
    {
        c.Surface(Theme.Accent);
        c.IconAndLabel((x, y, s) => c.Icon("mic", x, y, s, Theme.Ok), "Label", Theme.Text);
    }, style: style);

    // ---- older profiles ----

    [Theory]
    [InlineData("""{ }""", null, null, null, null)]
    [InlineData("""{ "style": { "preset": "glass", "font": "Inter", "textColor": "#ff8800", "background": "#102030", "textSize": 120 } }""", "glass", "Inter", "#ff8800", "#102030")]
    [InlineData("""{ "style": { "background": "#ffffff" } }""", null, null, null, "#ffffff")]
    public void An_older_profile_looks_the_same_as_the_theme_My_deck(string json, string? preset, string? font, string? text, string? background)
    {
        var profile = ProfileJson.Parse(json);
        Assert.Equal(Themes.Mine, profile.Theme);
        var before = new KeyStyle { Preset = preset, Font = font, TextColor = text, Background = background, TextSize = profile.Style?.TextSize };
        Assert.Equal(Draw(before), Draw(Themes.ForKey(Themes.StyleOf(profile, "main", night: false), new Slot { Action = "x" }, 1)));
        Assert.Null(Themes.SaverStyle(profile, false)); // the screensaver stays as well
        Assert.Null(profile.Style?.Background);

        // Saved and read again it is the same.
        var saved = JsonSerializer.Serialize(profile, ProfileJson.Options);
        Assert.Equal(saved, JsonSerializer.Serialize(ProfileJson.Parse(saved), ProfileJson.Options));
    }

    [Fact]
    public void Day_and_night_looks_become_one_theme_with_two_sets_of_colors()
    {
        var profile = ProfileJson.Parse("""
            { "style": { "preset": "cartoon", "font": "Inter", "iconSize": 130 }, "visuals": { "theme": { "switch": "time", "dayFrom": "06:00",
              "day": { "palette": "sky", "brightness": 90 }, "night": { "palette": "harbour", "look": "glass", "brightness": 40 } } } }
            """);
        var theme = profile.Themes[Themes.Mine];
        Assert.Equal(("#bfe0f5", "#0c2a35"), (theme.Day.Background, theme.Night!.Background));
        var (day, night) = (Themes.StyleOf(profile, "main", false)!, Themes.StyleOf(profile, "main", true)!);
        Assert.Equal((KeyStyle.Cartoon, KeyStyle.Glass), (day.Preset, night.Preset));
        Assert.Equal(("Inter", 130, true), (night.Font, night.IconSize!.Value, night.Adapt));
        var turn = profile.Visuals!.Theme!;
        Assert.Equal((90, 40, "06:00"), (turn.DayBrightness, turn.NightBrightness, turn.DayFrom));
        Assert.Null(turn.Day);
        Assert.True(turn.NightAt(new DateTime(2026, 12, 24, 5, 0, 0), () => null));
    }

    [Theory]
    [InlineData("never", true), InlineData("night", true), InlineData("day", false), InlineData("windows", false)]
    public void Without_turns_the_deck_keeps_one_set_of_colors_and_its_brightness(string rule, bool night)
    {
        var turn = ProfileJson.Parse($$"""{ "theme": "Modern", "visuals": { "theme": { "switch": "{{rule}}" } } }""").Visuals!.Theme!;
        Assert.Equal((night, rule == "windows"), (turn.NightAt(DateTime.Now, () => false), turn.TakesTurns));
        Assert.NotEqual("never", turn.Switch);
    }

    // ---- what wins ----

    [Fact]
    public void A_keys_own_look_wins_over_the_pages_theme_and_that_over_the_decks()
    {
        var profile = ProfileJson.Parse("""
            { "theme": "glass", "themes": { "Mint": { "day": { "background": "#aaffcc" } } },
              "pages": { "main": {}, "music": { "theme": "mint", "keys": [ { "action": "a", "style": { "background": "#ff0000" } } ] }, "typo": { "theme": "gone" } } }
            """);
        Assert.Equal(["Glass", "Mint", "Glass"], new[] { "main", "music", "typo" }.Select(p => Themes.NameFor(profile, p)));
        var music = Themes.StyleOf(profile, "music", false);
        Assert.Equal("#aaffcc", Themes.ForKey(music, null, 0)!.Background);
        Assert.Equal("#ff0000", Themes.ForKey(music, profile.Pages["music"].Keys[0], 0)!.Background);
    }

    [Fact]
    public void Icons_take_the_themes_accents_but_red_and_own_colors_stay()
    {
        var colors = new ThemeColors { Background = "#101010", Accent = "#aa66ff", Accent2 = "#44ddff", Active = "#66ff66", Warning = "#ffaa00" };
        SKColor Icon(SKColor drawn, string icons = DeckTheme.Varied, int key = 0, string? settings = null)
        {
            var slot = new Slot { Action = "x", Settings = settings is null ? null : JsonDocument.Parse(settings).RootElement };
            var style = Themes.ForKey(new DeckTheme { Day = colors, Icons = icons }.StyleAt(false), slot, key);
            var result = SKColors.Empty;
            KeyRenderer.RenderPreviewPng(c => { c.Surface(drawn); result = c.IconColor(drawn); }, style: style);
            return result;
        }
        Assert.Equal(C("#aa66ff"), Icon(Theme.Accent));
        Assert.Equal(C("#66ff66"), Icon(Theme.Ok));
        Assert.Equal(C("#44ddff"), Icon(C("#38bdf8")));
        Assert.Equal(C("#1db954"), Icon(C("#1db954"))); // a brand's color
        Assert.Equal(C("#aa66ff"), Icon(C("#1db954"), DeckTheme.One));
        Assert.Equal(C("#44ddff"), Icon(Theme.Accent, DeckTheme.Two, key: 1));
        Assert.Equal(Theme.Error, Icon(Theme.Error, DeckTheme.One));
        Assert.Equal(Theme.Accent, Icon(Theme.Accent, settings: """{ "color": "#f59e0b" }"""));
    }

    [Fact]
    public void Live_states_use_active_and_warning_unless_the_key_has_its_own()
    {
        var theme = new DeckTheme { Day = new ThemeColors { Background = "#101010", Accent = "#aa66ff", Active = "#66ff66", Warning = "#ffaa88" } };
        SKColor Shown(string state, Dictionary<string, LiveLook>? own = null)
        {
            LiveShown shown = default;
            var style = KeyStyle.Merge(theme.StyleAt(false), new KeyStyle { Live = new LiveKey(LiveStateAttribute.Of(typeof(Dockhand.Actions.Info.TimerAction)), own) });
            KeyRenderer.RenderPreviewPng(c => { Assert.True(c.Live(state, out shown, progress: 0.5f)); Assert.Equal(shown.Color, c.IconColor(shown.Color)); }, style: style);
            return shown.Color;
        }
        Assert.Equal(C("#66ff66"), Shown("running"));
        Assert.Equal(C("#ffaa88"), Shown("ending"));
        Assert.Equal(Theme.Ok, Shown("running", new() { ["running"] = new LiveLook { Color = "#34d399" } }));
    }

    [Fact]
    public void The_screensaver_follows_the_theme()
    {
        var profile = ProfileJson.Parse("""{ "theme": "Modern", "screen": { "keys": [ { "show": "text", "label": "Hi", "seeThrough": false } ] } }""");
        using var day = SKBitmap.Decode(DeckRuntime.ScreensaverKey(profile.Screen!, 0, 6, DateTime.Now, Themes.SaverStyle(profile, false)));
        using var night = SKBitmap.Decode(DeckRuntime.ScreensaverKey(profile.Screen!, 0, 6, DateTime.Now, Themes.SaverStyle(profile, true)));
        Assert.Equal((C("#f7f7f5"), C("#1a1b20")), (day.GetPixel(5, 5), night.GetPixel(5, 5)));
    }

    // ---- files ----

    private const string Dark = """
        system: "base16"
        name: "Test Night"
        author: "Someone"
        palette:
          base00: "#101820"
          base01: "#202830"
          base02: "#303840"
          base05: "#d0d8e0"
          base07: "#f8fcff"
          base09: "#ff9944"
          base0B: "#55cc77"
          base0D: "#5599ff"
          base0E: "#bb77ff"
        """;

    [Fact]
    public void A_base16_scheme_gives_colors_for_day_and_night()
    {
        var (name, theme) = ThemeFiles.FromText(Dark);
        Assert.Equal("Test Night", name);
        Assert.Equal(new ThemeColors { Background = "#101820", Text = "#d0d8e0", Accent = "#5599ff", Accent2 = "#bb77ff", Active = "#55cc77", Warning = "#ff9944" }, theme.Night);
        Assert.Equal("#f8fcff", theme.Day.Background);
        Assert.True(theme.Day.Reads);

        // The older form, and a light scheme.
        var light = ThemeFiles.FromText("scheme: 'Paper'\nbase00: 'ffffff'\nbase02: 'dddddd'\nbase05: '222222'\nbase07: '000000'\nbase09: 'aa4400'\nbase0B: '006600'\nbase0D: '0044aa'\nbase0E: '660088'");
        Assert.Equal(("Paper", "#ffffff", "#000000"), (light.Name, light.Theme.Day.Background, light.Theme.Night!.Background));
        Assert.True(light.Theme.Night.Reads);

        Assert.Contains("base0D", Assert.Throws<ThemeFileException>(() => ThemeFiles.FromText(Dark.Replace("base0D", "base0x"))).Message);
        Assert.Contains("base00", Assert.Throws<ThemeFileException>(() => ThemeFiles.FromText("hello")).Message);
        Assert.Equal(6, ThemeFiles.ReadyMade.Count);
        Assert.All(ThemeFiles.ReadyMade, t => Assert.True(t.Theme.Day.Reads && t.Theme.Night!.Reads, t.Name));
    }

    private static byte[] Skin(string entry, string text)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry(entry).Open()))
            writer.Write(text);
        return memory.ToArray();
    }

    [Fact]
    public void A_winamp_skin_gives_its_playlist_colors_and_font()
    {
        var (name, theme) = ThemeFiles.Read(Skin("Green/PLEDIT.TXT", "[Text]\r\nNormal=#00FF00\r\nCurrent=#FFFF00\r\nNormalBG=#001100\r\nSelectedBG=#3355FF\r\nFont=Arial\r\n"), "Green");
        Assert.Equal(("Green", "Arial", "#001100", "#00ff00", "#ffff00"), (name, theme.Font, theme.Day.Background, theme.Day.Text, theme.Day.Accent));
        Assert.Null(theme.Night);
        Assert.Contains("pledit.txt", Assert.Throws<ThemeFileException>(() => ThemeFiles.Read(Skin("main.bmp", ""), "x")).Message);
        Assert.Throws<ThemeFileException>(() => ThemeFiles.Read([(byte)'P', (byte)'K', 1, 2, 3], "x"));
        Assert.True(ThemeFiles.Read(Skin("pledit.txt", new string('x', 5_000_000)), "x").Theme.Day.Reads); // only the start is read
    }

    [Fact]
    public void A_shared_theme_holds_looks_and_nothing_else()
    {
        var theme = Themes.BuiltIn[1].Theme with { Font = "Inter", Icons = DeckTheme.Two, AsBefore = true };
        var text = ThemeFiles.Write("Räume & \u201CGlas\u201D", theme);
        Assert.Equal(("Räume & \u201CGlas\u201D", theme with { AsBefore = false }), ThemeFiles.FromText(text));

        var (name, odd) = ThemeFiles.FromText("""
            { "app": "Dockhand", "name": "  A name that is much too long for a card  ", "pages": { "main": {} }, "theme": { "look": "exe", "font": "a\u0007b", "icons": "?", "asBefore": true, "keys": [ 1 ],
              "day": { "background": "red; run", "text": "#ABCDEF" } } }
            """);
        Assert.Equal("A name that is much too", name);
        Assert.Equal(new DeckTheme { Day = new ThemeColors { Text = "#abcdef" } }, odd);
    }

    [Fact]
    public void A_picture_gives_a_readable_theme()
    {
        foreach (var main in new[] { SKColors.Navy, SKColors.Yellow, SKColors.White, SKColors.Black, SKColors.Gray })
        {
            using var surface = SKSurface.Create(new SKImageInfo(200, 200));
            surface.Canvas.Clear(main);
            using var paint = new SKPaint { Color = SKColors.OrangeRed };
            surface.Canvas.DrawCircle(100, 100, 50, paint);
            using var picture = surface.Snapshot();
            var theme = ThemeFiles.FromPicture(picture);
            Assert.True(theme.Day.Reads && theme.Night!.Reads, main.ToString());
            Assert.True(Contrast.Luminance(C(theme.Day.Background!)) > Contrast.Luminance(C(theme.Night!.Background!)));
        }
        Assert.Throws<ThemeFileException>(() => ThemeFiles.FromPicture("/no/such.png"));
    }
}

/// <summary>Choosing and changing themes in the editor.</summary>
public sealed class ThemeEditorTests : EditorWindowTests
{
    private const string Office = """
        { "startPage": "Office", "style": { "background": "#1a1b20" }, "pages": {
          "Office": { "keys": [ { "action": "audio.mute", "settings": { "device": "microphone" } }, { "action": "info.timer", "settings": { "label": "Tea", "minutes": 3 } }, { "action": "info.clock" },
                                { "action": "system.url", "settings": { "url": "https://example.com", "label": "Board", "icon": "layout-dashboard" }, "style": { "preset": "cartoon", "background": "#d94fc4" } },
                                { "action": "system.hotkey", "settings": { "keys": ["Win+Shift+S"], "label": "Snip", "icon": "camera" } }, { "action": "system.hotkey", "settings": { "keys": ["Ctrl+Shift+M"], "label": "Chat", "icon": "message-circle" } } ],
                      "knobs": [ { "action": "deck.brightness" }, { "action": "media.volume" } ] },
          "Media": { "keys": [ { "action": "media.key" }, { "action": "info.stats" }, { "action": "media.nowPlaying" }, { "action": "system.launch", "settings": { "label": "Mixer", "icon": "sliders-horizontal" } }, { "action": "info.clock" }, { "action": "deck.toggle", "settings": { "label": "Lights" } } ] } } }
        """;

    [Fact]
    public Task The_tour_through_the_theme_screens()
    {
        var session = Session(Office);
        return WithWindow(session, async d =>
        {
            Profile Now() => session.Document.Profile;
            await d.Click("DeckButton");
            await d.Settle();
            d.Shot("themes-1-deck.png");
            Assert.Equal(Themes.Mine, d.Find<TextBlock>("ThemeName").Text);

            // One click switches the deck.
            await d.Click("ChangeTheme");
            await d.Settle();
            d.Shot("themes-2-choose.png");
            var before = session.KeyImage(1);
            await d.Click("Theme_Glass");
            Assert.Equal("Glass", Now().Theme);
            Assert.NotEqual(before, session.KeyImage(1));
            d.Shot("themes-2b-glass.png");
            await d.Click("Theme_Cartoon");
            d.Shot("themes-2c-cartoon.png");
            await d.Click("Theme_Modern");

            // Changing a built-in theme makes a copy, in one step.
            await d.Click("EditTheme");
            await d.Click("Colors_day");
            Assert.False(session.Night);
            await d.Click("Color_Background");
            var hex = Popup<TextBox>(d, "PickerHex");
            hex.Text = "#ffd9b0";
            await d.Settle();
            d.Shot("themes-3-edit.png");
            Assert.Equal(("My modern", "#ffd9b0"), (Now().Theme, Now().Themes["My modern"].Day.Background));
            Assert.Equal("Saved as My modern. Modern is unchanged.", d.Find<TextBlock>("NoticeText").Text);
            Assert.True(d.Find<Border>("Notice").IsVisible);
            await d.Click("NoticeUndo");
            Assert.Equal(["Modern", Themes.Mine], [Now().Theme!, .. Now().Themes.Keys]);
            Assert.False(d.Find<Border>("Notice").IsVisible);

            // Unreadable text is noticed, and fixed with a click.
            session.EditTheme(t => t with { Day = t.Day with { Text = "#eeeeee" } });
            await d.Settle();
            Assert.True(d.Find<Grid>("HardToRead").IsVisible);
            await d.Click("FixText");
            Assert.False(d.Find<Grid>("HardToRead").IsVisible);

            await d.Click("Fold_theme");
            d.Find<Button>("DeleteTheme").BringIntoView();
            await d.Settle();
            d.Shot("themes-3b-more.png");
            await d.Click("Fold_theme");
            await d.Click("Look_cartoon");
            await d.Click("Icons_two");
            Assert.Equal((KeyStyle.Cartoon, DeckTheme.Two), (session.Theme.Look, session.Theme.Icons));
            d.Find<TextBox>("ThemeRename").Text = "glass";
            await d.Settle();
            Assert.Equal("My modern", Now().Theme); // taken
            d.Find<TextBox>("ThemeRename").Text = "Sunrise";
            await d.Settle();
            Assert.Equal(("Sunrise", "Sunrise"), (Now().Theme, session.ThemeName));
            d.Find<ToggleSwitch>("OwnNight").IsChecked = false;
            await d.Settle();
            Assert.Null(session.Theme.Night);
            Assert.Null(d.Try<Button>("Colors_night"));
            d.Find<ToggleSwitch>("OwnNight").IsChecked = true;
            await d.Settle();
            Assert.True(session.Theme.Night!.Reads);
            Assert.True(session.Night);

            await d.Click("DeleteTheme");
            Assert.Equal("Modern", Now().Theme);
            await d.Click("NoticeUndo");
            Assert.Equal("Sunrise", Now().Theme);

            // The key with a look of its own kept it all the time.
            await d.Click("DeckBack");
            Assert.Equal("cartoon", session.SlotOf(Control.Key(3))!.Style!.Preset);
            await d.Click("ResetLooks");
            Assert.Null(session.SlotOf(Control.Key(3))!.Style);
            await d.Click("NoticeUndo");
            Assert.NotNull(session.SlotOf(Control.Key(3))!.Style);
        }, height: 860);
    }

    [Fact]
    public Task A_page_can_have_its_own_theme_and_new_ones_can_be_added()
    {
        var session = Session(Office);
        return WithWindow(session, async d =>
        {
            Profile Now() => session.Document.Profile;
            await d.Click("DeckButton");
            await d.Click("ChangeTheme");
            d.Find<ComboBox>("ThemeFor").SelectedIndex = 2;
            await d.Settle();
            Assert.Equal("Media", session.Page);
            Assert.Null(d.Try<Button>("SameAsDeck"));
            await d.Click("Theme_Cartoon");
            Assert.Equal((Themes.Mine, "Cartoon"), (Now().Theme, Now().Pages["Media"].Theme));
            d.Shot("themes-5-page.png");
            await d.Click("SameAsDeck");
            Assert.Null(Now().Pages["Media"].Theme);
            d.Find<ComboBox>("ThemeFor").SelectedIndex = 0;
            await d.Settle();
            session.SelectPage("Office");

            await d.Click("AddTheme");
            await d.Settle();
            d.Shot("themes-4-add.png");
            await d.Click("Fold_paste");
            await d.Click("AddScheme");
            Assert.Contains("base00", d.Find<TextBlock>("PasteProblem").Text);
            await d.Click("Ready_Solarized");
            Assert.Equal("Solarized", Now().Theme);
            Assert.Equal(DeckScreen.EditTheme, session.ThemeScreen);
            await d.Settle();
            Assert.True(session.Night); // a dark scheme shows as people know it
            d.Shot("themes-4b-solarized.png");
            session.AddTheme("Solarized", ThemeFiles.ReadyMade[0].Theme);
            Assert.Equal("Solarized 2", Now().Theme);

            // The menus and a renamed page go along.
            session.SetThemePage("Media");
            session.UseTheme("solarized");
            session.SelectPage("Media");
            session.RenamePage("Songs");
            Assert.Equal("solarized", Now().Pages["Songs"].Theme);
            session.CloseDeckStyle();
            Assert.Null(session.ThemePage);
            await d.Settle();
        }, height: 860);
    }

    [Fact]
    public Task A_theme_that_is_changed_from_a_page_does_not_touch_the_deck()
    {
        var session = Session(Office);
        return WithWindow(session, async d =>
        {
            var profile = session.Document.Profile;
            session.EditDeckStyle();
            session.SetThemePage("Media");
            session.UseTheme("Glass");
            session.EditTheme(t => t with { Font = "Inter" });
            Assert.Equal(("My glass", Themes.Mine), (profile.Pages["Media"].Theme, profile.Theme));
            Assert.Equal("Inter", profile.Themes["My glass"].Font);
            await d.Settle();
        });
    }

    private static T Popup<T>(Driver d, string name) where T : Avalonia.Controls.Control
    {
        var flyout = (Flyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(d.Find<Button>("Color_Background"))!;
        return Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants((Avalonia.LogicalTree.ILogical)flyout.Content!).OfType<T>().Single(c => c.Name == name);
    }
}
