#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Dockhand.Core.Configuration;
using Dockhand.Editor;

namespace Dockhand.Tests;

/// <summary>"Show while in front" and the other items of a page's right-click menu.</summary>
public sealed class PageAppsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dockhand-pages").FullName;

    [Fact]
    public async Task Apps_are_added_and_removed_in_the_page_menu()
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """{ "pages": { "main": {}, "code": { "apps": ["Code"] } } }""");
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), null,
                new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
            session.SelectPage("code");
            var window = new MainWindow(session) { Width = 1180, Height = 800 };
            window.Show();
            async Task Settle()
            {
                for (var i = 0; i < 8; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            await Settle();
            Button Tab(string page) => window.GetLogicalDescendants().OfType<Button>().Single(b => b.Tag is string t && t == page);
            var flyout = window.PageAppsFlyout();
            flyout.ShowAt(Tab("code"));
            await Settle();
            var panel = (Panel)flyout.Content!;
            var typed = panel.Children.OfType<TextBox>().Single(t => t.Name == "PageAppName");
            typed.Text = "chrome.exe";
            typed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Equal(["Code", "chrome.exe"], session.PageApps);
            Assert.Equal("", typed.Text);
            await Settle();
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
            {
                var root = TopLevel.GetTopLevel(panel)!;
                root.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-page-menu.png"));
            }

            var chips = panel.Children.OfType<WrapPanel>().Single();
            chips.Children.OfType<Button>().First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(["chrome.exe"], session.PageApps);
            flyout.Hide();
            await Settle();

            // A right-click on a tab brings that page up with its menu.
            var at = Tab("main").TranslatePoint(new Avalonia.Point(10, 10), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            await Settle();
            Assert.Equal("main", session.Page);
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } folder)
                window.CaptureRenderedFrame()!.Save(Path.Combine(folder, "editor-page-context.png"));

            MenuItem Item(string page, string text) => window.PageMenu(Tab(page)).Items.OfType<MenuItem>().Single(i => ((string)i.Header!).StartsWith(text, StringComparison.Ordinal));
            void Choose(MenuItem item) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Assert.False(Item("main", "This is the home page").IsEnabled);
            session.SelectPage("code");
            Choose(Item("code", "Make this the home page"));
            Assert.Equal("code", session.HomePage);

            var rename = window.RenameFlyout();
            rename.ShowAt(Tab("code"));
            await Settle();
            var name = ((Panel)rename.Content!).Children.OfType<TextBox>().Single();
            void Enter() => name.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            name.Text = "main"; // taken
            Enter();
            Assert.True(rename.IsOpen);
            name.Text = "work";
            Enter();
            await Settle();
            Assert.False(rename.IsOpen);
            Assert.Equal(["main", "work"], session.Document.Pages);

            Choose(Item("work", "Delete page"));
            await Settle();
            Assert.Equal(["main"], session.Document.Pages);
            Assert.False(Item("main", "Delete page").IsEnabled); // the last one stays
            session.Undo();
            Assert.Equal(["main", "work"], session.Document.Pages);
            window.Close();
            return true; // makes this Dispatch<T>, which waits for the async body
        }, CancellationToken.None);
    }

    public void Dispose()
    {
        // a render may still be writing its cached frame when the test ends
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
