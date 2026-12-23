using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Device;
using Dockhand.Editor;

namespace Dockhand.Tests;

public sealed class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<EditorApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static readonly Lazy<HeadlessUnitTestSession> Shared = new(() => HeadlessUnitTestSession.StartNew(typeof(HeadlessApp)));

    public static HeadlessUnitTestSession Session => Shared.Value;
}

public sealed class EditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-ed-" + Guid.NewGuid().ToString("N"));

    private string Profile(string json)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, json);
        return path;
    }

    private const string Sample = """
        // hand-written
        {
          "brightness": 40,
          "pages": {
            "main": { "keys": [ { "action": "deck.page", "settings": { "page": "apps" } } ] },
            "apps": { "keys": [ null, { "action": "system.hotkey", "title": "Mute", "settings": { "keys": ["Ctrl+M"] } } ] }
          }
        }
        """;

    [Fact]
    public void Profile_edits_trim_lists_rename_pages_and_back_up_comments()
    {
        var path = Profile(Sample);
        var doc = new ProfileDocument(path);
        Assert.Equal(["main", "apps"], doc.Pages);

        doc.Set("apps", Control.Key(1), null);
        Assert.Empty(doc.Profile.Pages["apps"].Keys); // trailing nulls removed
        doc.Set("main", Control.Knob(2), new Slot { Action = "media.volume" });
        Assert.Equal(3, doc.Profile.Pages["main"].Knobs.Count);

        doc.RenamePage("apps", "launch");
        Assert.Equal(["main", "launch"], doc.Pages);
        Assert.Equal("launch", doc.Profile.Pages["main"].Keys[0]!.Settings!.Value.GetProperty("page").GetString());

        doc.Save();
        Assert.True(File.Exists(doc.BackupPath));
        Assert.Contains("hand-written", File.ReadAllText(doc.BackupPath));
        var reread = ProfileJson.Parse(File.ReadAllText(path));
        Assert.Equal(["main", "launch"], reread.Pages.Keys);
        Assert.DoesNotContain("\"title\": null", File.ReadAllText(path));
        Assert.Throws<InvalidOperationException>(() => doc.RenamePage("main", "launch"));
    }

    [Fact]
    public void Settings_editor_drops_defaults_and_validates()
    {
        using var catalog = new ActionCatalogView();
        var fields = catalog.Fields("system.hotkey");
        var editor = new SettingsEditor(fields, null);
        var keys = fields.Single(f => f.Key == "keys");
        var delay = fields.Single(f => f.Key == "delayMs");
        var color = fields.Single(f => f.Key == "color");

        Assert.Null(editor.SetText(keys, "Ctrl+C\n\n  Ctrl+V "));
        Assert.Equal("Enter a whole number.", editor.SetText(delay, "abc"));
        Assert.Null(editor.SetText(delay, "30")); // the default: not stored
        Assert.Equal("Use #rrggbb.", editor.SetText(color, "blue"));
        Assert.Null(editor.SetText(color, "#a78bfa"));

        var json = editor.ToElement()!.Value;
        Assert.Equal(["Ctrl+C", "Ctrl+V"], json.GetProperty("keys").EnumerateArray().Select(e => e.GetString()));
        Assert.False(json.TryGetProperty("delayMs", out _));
        Assert.Equal("#a78bfa", json.GetProperty("color").GetString());
    }

    [Fact]
    public void Offline_previews_render_every_built_in_action()
    {
        using var catalog = new ActionCatalogView();
        foreach (var r in catalog.Registry.All)
        {
            var png = catalog.Preview(new Slot { Action = r.Id });
            Assert.True(png.Length > 100, r.Id);
        }
    }

    [Fact]
    public async Task Editor_window_selects_controls_and_saves_changes()
    {
        var path = Profile(Sample);
        await HeadlessApp.Session.Dispatch(() =>
        {
            // A pipe name nobody serves: this test must not talk to a deck another test runs.
            using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), client: new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
            var window = new MainWindow(session);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var before = File.ReadAllText(path);
            foreach (var c in new[] { Control.Key(0), Control.Key(1), Control.Button(0), Control.Knob(0) })
            {
                session.Select(c);
                Dispatcher.UIThread.RunJobs();
            }
            session.SelectPage("apps");
            session.Select(Control.Key(1));
            Dispatcher.UIThread.RunJobs();
            session.SelectPage("main");
            session.Select(Control.Knob(0));
            Dispatcher.UIThread.RunJobs();
            Assert.False(session.Document.Dirty, "just looking must not change the profile");
            Assert.Equal(before, File.ReadAllText(path));
            Assert.Contains(window.GetLogicalDescendantsOfType<Avalonia.Controls.Button>(), b => b.Name == "Tile_Action_media.volume");

            session.SetAction(Control.Knob(0), "media.volume");
            session.SaveIfDirty();
            Assert.Equal("media.volume", ProfileJson.Parse(File.ReadAllText(path)).Pages["main"].Knobs[0]!.Action);

            session.SelectPage("apps");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("apps", session.Page);
            window.Close();
        }, CancellationToken.None);
    }

    private EditorSession OfflineSession(string path) =>
        new(new DeckPaths(path, Path.Combine(_dir, "data")), client: new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));

    [Fact]
    public void Controls_move_swap_copy_and_paste()
    {
        using var session = OfflineSession(Profile(Sample));
        session.SelectPage("apps");
        Assert.True(session.Move(Control.Key(1), Control.Key(4)));
        Assert.Null(session.SlotOf(Control.Key(1)));
        Assert.Equal("Mute", session.SlotOf(Control.Key(4))!.Title);
        Assert.Equal(Control.Key(4), session.Selected);

        session.SetAction(Control.Key(0), "info.timer");
        Assert.True(session.Move(Control.Key(4), Control.Key(0)));
        Assert.Equal("system.hotkey", session.SlotOf(Control.Key(0))!.Action);
        Assert.Equal("info.timer", session.SlotOf(Control.Key(4))!.Action);

        // A copy is independent of the original and works on another page.
        session.Copy(Control.Key(0));
        session.SelectPage("main");
        Assert.True(session.Paste(Control.Button(1)));
        session.SetTitle(Control.Button(1), "Other");
        session.SelectPage("apps");
        Assert.Equal("Mute", session.SlotOf(Control.Key(0))!.Title);
        Assert.Equal("Ctrl+M", session.SlotOf(Control.Key(0))!.Settings!.Value.GetProperty("keys")[0].GetString());

        session.Cut(Control.Key(0));
        Assert.Null(session.SlotOf(Control.Key(0)));
        Assert.True(session.Paste(Control.Key(0)));

        // A turn-only action doesn't fit a key, neither pasted nor swapped in.
        session.SetAction(Control.Knob(0), "media.volume");
        Assert.False(session.Move(Control.Knob(0), Control.Key(2)));
        Assert.False(session.Move(Control.Key(0), Control.Knob(0)));
        session.Copy(Control.Knob(0));
        Assert.False(session.Paste(Control.Key(2)));
        Assert.True(session.Paste(Control.Knob(2)));
    }

    [Fact]
    public void Undo_and_redo_cover_every_kind_of_edit()
    {
        using var session = OfflineSession(Profile(Sample));
        var original = session.Document.Serialize();
        Assert.False(session.Document.CanUndo);

        session.SelectPage("apps");
        session.Move(Control.Key(1), Control.Key(4));      // 1 step, though two controls change
        session.SetTitle(Control.Key(4), "M");             // 1 step: typing
        session.SetTitle(Control.Key(4), "Mi");
        session.SetTitle(Control.Key(4), "Mic");
        session.Clear(Control.Key(4));                     // 1 step
        session.RenamePage("launch");                      // 1 step
        session.AddPage();                                 // 1 step, and shows the new page
        session.SetBrightness(70);                         // 1 step
        var final = session.Document.Serialize();

        session.Undo();
        Assert.Equal(40, session.Document.Profile.Brightness);
        session.Undo();
        Assert.Equal("launch", session.Page);              // the added page is gone
        session.Undo();
        Assert.Equal("apps", session.Page);
        session.Undo();
        Assert.Equal("Mic", session.SlotOf(Control.Key(4))!.Title);
        session.SelectPage("main");
        session.Undo();
        Assert.Equal("apps", session.Page);                // goes to where the edit was
        Assert.Equal("Mute", session.SlotOf(Control.Key(4))!.Title);
        session.Undo();
        Assert.Equal(original, session.Document.Serialize());
        Assert.False(session.Document.CanUndo);
        session.Undo();                                    // nothing left: no effect

        while (session.Document.CanRedo)
            session.Redo();
        Assert.Equal(final, session.Document.Serialize());

        session.Undo();
        session.Clear(Control.Key(0));                     // empty key: not an edit
        Assert.True(session.Document.CanRedo);
        session.SetBrightness(10);
        Assert.False(session.Document.CanRedo);            // a new edit drops the redo steps

        session.SaveIfDirty();
        session.Undo();
        Assert.True(session.Document.Dirty, "an undo after saving is saved too");
    }

    [Fact]
    public void Home_page_can_be_chosen_and_undone()
    {
        using var session = OfflineSession(Profile(Sample));
        Assert.Equal("main", session.HomePage);
        session.SelectPage("apps");
        session.SetHomePage();
        Assert.Equal("apps", session.HomePage);
        session.RenamePage("launch");
        Assert.Equal("launch", session.HomePage);
        session.Undo();
        session.Undo();
        Assert.Equal("main", session.HomePage);
    }

    [Fact]
    public void A_program_belongs_to_one_page_and_moves_with_renames_and_undo()
    {
        using var session = OfflineSession(Profile(Sample));
        session.SelectPage("main");
        session.SetPageApps(["Code.exe", " chrome ", "code"]);
        Assert.Equal(["Code.exe", "chrome"], session.PageApps);

        session.SelectPage("apps");
        session.SetPageApps(["Chrome.exe"]);
        Assert.Equal(["Code.exe"], session.Document.Profile.Pages["main"].Apps!);
        session.RenamePage("web");
        Assert.Equal(["Chrome.exe"], session.PageApps);

        session.SaveIfDirty();
        Assert.Contains("\"apps\"", File.ReadAllText(session.Document.Path));
        session.SetPageApps([]);
        Assert.Null(session.Document.Profile.Pages["web"].Apps);
        session.Undo();
        Assert.Equal(["Chrome.exe"], session.PageApps);
    }

    [Fact]
    public void Each_control_only_offers_actions_that_work_on_it()
    {
        using var catalog = new ActionCatalogView();
        var key = catalog.For(Control.Key(0)).Select(r => r.Id).ToList();
        var button = catalog.For(Control.Button(0)).Select(r => r.Id).ToList();
        var knob = catalog.For(Control.Knob(0)).Select(r => r.Id).ToList();

        Assert.Contains("info.clock", key);
        Assert.DoesNotContain("info.clock", button);
        Assert.DoesNotContain("info.stats", knob);
        Assert.DoesNotContain("media.volume", key);
        Assert.DoesNotContain("media.volume", button);
        Assert.Contains("media.volume", knob);
        Assert.All([key, button, knob], list => Assert.Contains("system.hotkey", list));

        Assert.Equal(["deck.brightness", "info.timer", "knob.keys", "media.volume", "toggl.knob"],
            catalog.For(Control.Knob(0)).Where(r => r.CanTurn).Select(r => r.Id).Where(id => id != "toggl.timer").Order());
        Assert.All(catalog.Registry.All.Where(r => r.Placement == ActionPlacement.Knob), r => Assert.True(r.CanTurn, r.Id));
    }

    [Fact]
    public async Task Other_inputs_tab_learns_a_shortcut_and_saves_the_row()
    {
        var path = Profile(Sample);
        await HeadlessApp.Session.Dispatch(() =>
        {
            using var session = OfflineSession(path);
            var window = new SettingsWindow(session);
            window.Show();
            window.Show(SettingsTab.Inputs);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(session.Document.Profile.Inputs);

            Click(window, "AddInput");
            Click(window, "Learn_0");
            Assert.Null(session.Document.Profile.Inputs); // no shortcut yet, so nothing to register
            Assert.Contains(window.GetLogicalDescendantsOfType<Avalonia.Controls.TextBlock>(), t => t.Text?.StartsWith("Press the key") == true);

            // A lone modifier keeps waiting; the real key finishes.
            window.KeyPress(Avalonia.Input.Key.LeftCtrl, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.ControlLeft, null);
            Assert.Null(session.Document.Profile.Inputs);
            window.KeyPress(Avalonia.Input.Key.F13, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.F13, null);
            Dispatcher.UIThread.RunJobs();
            var input = Assert.Single(session.Document.Profile.Inputs!);
            Assert.Equal(("F13", "key", 0, "press"), (input.Chord, input.Control, input.Index, input.Kind));

            // Pick what it stands for.
            var acts = window.GetLogicalDescendantsOfType<Avalonia.Controls.ComboBox>().Single(c => c.Name == "Acts_0");
            acts.SelectedIndex = acts.Items.Cast<string>().ToList().IndexOf("Knob 2 turned right");
            Dispatcher.UIThread.RunJobs();
            input = Assert.Single(session.Document.Profile.Inputs!);
            Assert.Equal(("knob", 1, "turnRight"), (input.Control, input.Index, input.Kind));

            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
            {
                Click(window, "AddInput");
                Click(window, "Learn_1");
                window.KeyPress(Avalonia.Input.Key.F12, Avalonia.Input.RawInputModifiers.Control | Avalonia.Input.RawInputModifiers.Alt | Avalonia.Input.RawInputModifiers.Shift, Avalonia.Input.PhysicalKey.F12, null);
                Click(window, "Add" + "Input");
                Click(window, "Learn_2");
                Dispatcher.UIThread.RunJobs();
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
#pragma warning disable CS0618 // simplest way to write a PNG
                Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)?.Save(Path.Combine(output, "settings-inputs.png"));
#pragma warning restore CS0618
                Click(window, "Remove_2");
                Click(window, "Remove_1");
            }

            Click(window, "Remove_0");
            Assert.Null(session.Document.Profile.Inputs);
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Pads_get_keys_with_their_own_shortcut_and_action()
    {
        var path = Profile(Sample);
        await HeadlessApp.Session.Dispatch(() =>
        {
            using var session = OfflineSession(path);
            var window = new SettingsWindow(session);
            window.Show();
            window.Show(SettingsTab.Inputs);
            Dispatcher.UIThread.RunJobs();

            Click(window, "AddPad");
            Assert.Equal("Pad 1", Assert.Single(session.Document.Profile.Pads!).Key);
            Click(window, "PadLearn_Pad 1_0");
            window.KeyPress(Avalonia.Input.Key.F13, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.F13, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("F13", session.Document.Profile.Pads!["Pad 1"].Keys[0]!.Chord);

            var action = window.GetLogicalDescendantsOfType<Avalonia.Controls.ComboBox>().Single(c => c.Name == "PadAction_Pad 1_0");
            action.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            var key = session.Document.Profile.Pads!["Pad 1"].Keys[0]!;
            Assert.NotEmpty(key.Action);
            Assert.Equal(["F13"], session.Document.Profile.AllInputs().Select(i => i.Chord));

            Click(window, "AddKey_Pad 1");
            Assert.Equal(2, session.Document.Profile.Pads!["Pad 1"].Keys.Count);

            // A knob on the pad: an action that turns gets a shortcut per direction.
            var volume = session.Catalog.Registry.Get("media.volume")!;
            var items = window.GetLogicalDescendantsOfType<Avalonia.Controls.ComboBox>().Single(c => c.Name == "PadAction_Pad 1_1");
            items.SelectedIndex = items.Items.Cast<string>().ToList().IndexOf(volume.Group is { Length: > 0 } g ? $"{g} \u00B7 {volume.DisplayName}" : volume.DisplayName);
            Dispatcher.UIThread.RunJobs();
            Click(window, "PadLearn_Pad 1_1_turnLeft");
            window.KeyPress(Avalonia.Input.Key.F14, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.F14, null);
            Click(window, "PadLearn_Pad 1_1_turnRight");
            window.KeyPress(Avalonia.Input.Key.F15, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.F15, null);
            Dispatcher.UIThread.RunJobs();
            var knob = session.Document.Profile.Pads!["Pad 1"].Keys[1]!;
            Assert.Equal(("F14", "F15"), (knob.TurnLeft, knob.TurnRight));
            Assert.Equal(["F13", "F14", "F15"], session.Document.Profile.AllInputs().Select(i => i.Chord));
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
            {
                window.Height = 900;
                Dispatcher.UIThread.RunJobs();
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
#pragma warning disable CS0618 // simplest way to write a PNG
                Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)?.Save(Path.Combine(output, "settings-pads.png"));
#pragma warning restore CS0618
            }
            Click(window, "PadRemove_Pad 1_1");
            Click(window, "RemovePad_Pad 1");
            Assert.Null(session.Document.Profile.Pads);
            window.Close();
        }, CancellationToken.None);
    }

    private static void Click(Avalonia.Controls.Window window, string name)
    {
        var button = window.GetLogicalDescendantsOfType<Avalonia.Controls.Button>().Single(b => b.Name == name);
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task Settings_window_shows_every_tab_without_changing_anything()
    {
        var path = Profile(Sample);
        await HeadlessApp.Session.Dispatch(() =>
        {
            using var session = OfflineSession(path);
            var window = new SettingsWindow(session);
            window.Show();
            foreach (var tab in Enum.GetValues<SettingsTab>())
            {
                window.Show(tab);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.False(session.Document.Dirty);

            // Turning the remote on shows its link right away.
            window.Show(SettingsTab.Remote);
            Dispatcher.UIThread.RunJobs();
            window.GetLogicalDescendantsOfType<Avalonia.Controls.ToggleSwitch>().First().IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(session.Document.Profile.Remote!.Enabled);
            Assert.Contains(window.GetLogicalDescendantsOfType<Avalonia.Controls.TextBox>(), t => t.Text?.StartsWith("http://") == true);
            session.Undo();
            Assert.False(session.Document.Profile.Remote is { Enabled: true });
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Keys_can_be_dragged_and_pasted()
    {
        var path = Profile(Sample);
        await HeadlessApp.Session.Dispatch(() =>
        {
            using var session = OfflineSession(path);
            var window = new MainWindow(session) { Width = 980 }; // narrow: the deck is drawn scaled down
            window.Show();
            session.SelectPage("apps");
            Dispatcher.UIThread.RunJobs();
            Point Center(Control c)
            {
                var frame = window.FrameOf(c);
                return frame.TranslatePoint(new Point(frame.Bounds.Width / 2, frame.Bounds.Height / 2), window)!.Value;
            }

            window.MouseDown(Center(Control.Key(1)), Avalonia.Input.MouseButton.Left);
            window.MouseMove(Center(Control.Key(3)));
            window.MouseMove(Center(Control.Key(5)));
            window.MouseUp(Center(Control.Key(5)), Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(session.SlotOf(Control.Key(1)));
            Assert.Equal("Mute", session.SlotOf(Control.Key(5))?.Title);

            void Click(Control c)
            {
                window.MouseDown(Center(c), Avalonia.Input.MouseButton.Left);
                window.MouseUp(Center(c), Avalonia.Input.MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            Click(Control.Key(5));
            window.KeyPress(Avalonia.Input.Key.C, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.C, "c");
            Click(Control.Key(0));
            Assert.Equal(Control.Key(0), session.Selected);
            window.KeyPress(Avalonia.Input.Key.V, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.V, "v");
            Assert.Equal("Mute", session.SlotOf(Control.Key(0))?.Title);
            window.KeyPress(Avalonia.Input.Key.Delete, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Delete, null);
            Assert.Null(session.SlotOf(Control.Key(0)));
            window.KeyPress(Avalonia.Input.Key.Z, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.Z, "z");
            Assert.Equal("Mute", session.SlotOf(Control.Key(0))?.Title);
            window.KeyPress(Avalonia.Input.Key.Y, Avalonia.Input.RawInputModifiers.Control, Avalonia.Input.PhysicalKey.Y, "y");
            Assert.Null(session.SlotOf(Control.Key(0)));

            window.Close();
        }, CancellationToken.None);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}

internal static class LogicalExtensions
{
    public static IEnumerable<T> GetLogicalDescendantsOfType<T>(this Avalonia.LogicalTree.ILogical root) =>
        Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<T>();
}
