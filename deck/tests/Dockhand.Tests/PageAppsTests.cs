#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Dockhand.Core.Configuration;
using Dockhand.Editor;

namespace Dockhand.Tests;

/// <summary>"Show while in front" in the editor's page menu.</summary>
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
            var menu = window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "PageMenu");
            var flyout = (Flyout)menu.Flyout!;
            flyout.ShowAt(menu);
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
