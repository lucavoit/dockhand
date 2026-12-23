#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Headless;
using Dockhand.Actions;
using Dockhand.Actions.Popups;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Dockhand.Editor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Control = Dockhand.Device.Control;
using Page = Dockhand.Core.Configuration.Page;

namespace Dockhand.Tests;

/// <summary>The menu of all pages, and the icons and colors of pages.</summary>
public sealed class PagesMenuTests : EditorWindowTests
{
    private const string Profile = """
        { "startPage": "Zeit", "pages": {
            "Zeit": { "icon": "clock", "color": "#38bdf8", "keys": [ { "menu": "Pages" }, { "action": "deck.page", "settings": { "page": "Media" } }, { "action": "deck.page", "settings": { "page": "Media", "icon": "star" } } ] },
            "Media": { "icon": "music", "color": "#4ade80" },
            "Stats": {},
            "pad": { "pad": { "rows": 1, "columns": 1 } } } }
        """;

    private sealed class FakeDisplay : IPopupDisplay
    {
        public bool IsAvailable => true;
        public volatile PopupPicture? Picture;
        public void Show(PopupPicture picture) => Picture = picture;
        public void Hide() => Picture = null;
    }

    private sealed class FakePages(Profile? profile = null) : IDeckPages
    {
        public Profile Profile { get; } = profile ?? ProfileJson.Parse(PagesMenuTests.Profile);
        public IReadOnlyList<string> Pages => [.. new PageEntries().All(Profile).Select(e => e.Id)];
        public string CurrentPage { get; set; } = "Zeit";
        public Page? FindPage(string name) => Profile.Pages.GetValueOrDefault(name);
        public void GoToPage(string page) => CurrentPage = page;
    }

    [Fact]
    public void It_lists_every_page_from_the_one_that_shows()
    {
        var pages = new FakePages { CurrentPage = "Media" };
        var menu = new PagesMenu(pages);
        Assert.Equal("Media", menu.Selected);
        Assert.Null(menu.Choose(pressed: true)); // it shows already
        menu.Turn(1);
        Assert.Equal("Stats", menu.Selected);
        menu.Turn(1);
        Assert.Equal("Zeit", menu.Selected);
        menu.Choose(pressed: false)!();
        Assert.Equal("Zeit", pages.CurrentPage);
        Assert.True(IconLibrary.Contains("panels-top-left"));

        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        foreach (var look in new[] { ChoiceMenu.List, ChoiceMenu.Dial })
        {
            var shot = new PagesMenu(pages) { Look = look };
            shot.Bind("Pages", new DeckMenu { Show = "pages", Look = look });
            var picture = new PopupPicture(shot.Size, shot.Round, 1, 0.7f, false, shot.Draw);
            using var surface = SKSurface.Create(new SKImageInfo((int)picture.Size.Width * 2, (int)picture.Size.Height * 2));
            surface.Canvas.Clear(new SKColor(0x33, 0x3b, 0x4d));
            picture.Paint(surface.Canvas, 2);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, $"pages-{look}.png"), data.ToArray());
        }
    }

    [Fact]
    public async Task A_key_opens_it_and_the_deck_goes_to_the_chosen_page()
    {
        var dir = Directory.CreateTempSubdirectory("dockhand-pages-").FullName;
        try
        {
            var path = Path.Combine(dir, "profile.json");
            File.WriteAllText(path, Profile);
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            var display = new FakeDisplay();
            builder.Services.AddSingleton<IPopupDisplay>(display);
            builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
            builder.Services.AddBuiltInActions();
            using var host = builder.Build();
            await host.StartAsync();
            var runtime = host.Services.GetRequiredService<DeckRuntime>();
            await Wait.Until(() => runtime.Model is not null);
            Assert.Null(runtime.FindPage("pad"));

            runtime.Simulate(new(Control.Key(0), InputKind.Down));
            runtime.Simulate(new(Control.Key(0), InputKind.Up));
            await Wait.Until(() => display.Picture is not null);
            runtime.Simulate(new(Control.Knob(1), InputKind.Turn, 1));
            runtime.Simulate(new(Control.Knob(1), InputKind.Down));
            await Wait.Until(() => runtime.CurrentPage == "Media");
            await host.StopAsync();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_deck_redraws_a_key_when_the_page_it_leads_to_changes()
    {
        using var catalog = new ActionCatalogView();
        var profile = ProfileJson.Parse(Profile);
        catalog.UseProfile(() => profile);
        var keys = profile.Pages["Zeit"].Keys;
        byte[] Show(int key) => catalog.Preview(keys[key], null, profile);
        Assert.Equal(catalog.Preview(new Slot { Action = "deck.page", Settings = JsonSerializer.SerializeToElement(new { page = "Media", icon = "music", color = "#4ade80" }) }), Show(1));
        var (follows, own) = (Show(1), Show(2));
        (profile.Pages["Media"].Icon, profile.Pages["Media"].Color) = ("film", "#ef4444");
        Assert.NotEqual(follows, Show(1));
        Assert.Equal(own, Show(2)); // it has an icon of its own
    }

    [Fact]
    public Task The_icon_and_color_are_set_on_the_page_tab()
    {
        var session = Session(Profile);
        return WithWindow(session, async d =>
        {
            Assert.Contains("Pages", session.Menus);
            Assert.True(session.Document.Profile.IsReadyMade("Pages"));
            Button Tab(string page) => d.Window.GetLogicalDescendants().OfType<Button>().Single(b => b.Tag is string t && t == page);
            bool HasIcon(string page) => Tab(page).GetLogicalDescendants().OfType<ContentControl>().Any(c => c.Name == "PageIcon");
            Assert.True(HasIcon("Zeit"));
            Assert.False(HasIcon("Stats"));

            session.SelectPage("Stats");
            await d.Settle();
            var menu = d.Window.PageMenu(Tab("Stats"));
            Assert.Contains(menu.Items.OfType<MenuItem>(), i => i.Header is "Icon and color\u2026");
            var flyout = d.Window.PageLookFlyout();
            flyout.ShowAt(Tab("Stats"));
            await d.Settle();
            var panel = (Avalonia.Controls.Control)flyout.Content!;
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
                TopLevel.GetTopLevel(panel)!.CaptureRenderedFrame()!.Save(Path.Combine(output, "page-look.png"));
            panel.GetLogicalDescendants().OfType<TextBox>().First(b => b.PlaceholderText == "#rrggbb").Text = "#f472b6";
            await d.Settle();
            Assert.Equal("#f472b6", session.Document.Profile.Pages["Stats"].Color);
            Assert.True(HasIcon("Stats")); // a dot, until there is an icon
            flyout.Hide();
            session.SetPageLook("Stats", "chart-column", "#f472b6");
            await d.Settle();
            d.Shot("page-tabs.png");
            var help = d.Find<Button>("HelpButton");
            Assert.True(Avalonia.VisualExtensions.TranslatePoint(help, new Avalonia.Point(help.Bounds.Width, 0), d.Window)!.Value.X <= d.Window.Bounds.Width); // the tabs make room

            // The Pages menu is arranged like the other ready-made ones, and keeps up with the pages.
            session.EditMenu("Pages");
            await d.Settle();
            d.Shot("pages-edit.png");
            Assert.Contains("Media", string.Join(' ', d.Find<StackPanel>("MenuPicks").GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)));
            session.ChangeMenu("Pages", m => m with { Items = [new("Stats", "Stats") { Label = "Numbers of today" }, new("Media", "Media") { Hidden = true }] });
            session.SelectPage("Stats");
            session.RenamePage("Numbers");
            Assert.Equal(("Numbers", "Numbers", "Numbers of today"), session.MenuOf("Pages")!.Items!.Select(i => (i.Id, i.Name, i.Label!)).First());
            var menuNow = new PagesMenu(new FakePages(session.Document.Profile) { CurrentPage = "Zeit" });
            menuNow.Bind("Pages", session.MenuOf("Pages")!);
            Assert.Equal("Zeit", menuNow.Selected);
            menuNow.Turn(1);
            Assert.Equal("Numbers of today", menuNow.Selected); // of two: Media is hidden
            menuNow.Turn(1);
            Assert.Equal("Zeit", menuNow.Selected);
            session.DeletePage();
            Assert.Equal(["Media"], session.MenuOf("Pages")!.Items!.Select(i => i.Id));
            session.Undo();
            Assert.Equal("chart-column", session.Document.Profile.Pages["Numbers"].Icon);
            session.Undo(); // the name
            session.Undo(); // the menu
            session.Undo(); // the icon and color
            Assert.Null(session.Document.Profile.Pages["Stats"].Icon);
            session.SetPageLook("Stats", "", "");
            Assert.DoesNotContain("\"icon\"", JsonSerializer.Serialize(session.Document.Profile.Pages["Stats"], ProfileJson.Options));
        });
    }
}
