using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Dockhand.Core.Actions;
using KeyCanvas = Dockhand.Core.Rendering.KeyCanvas;
using IconLibrary = Dockhand.Core.Rendering.IconLibrary;
using Avalonia.Controls.Primitives;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;

namespace Dockhand.Editor;

internal enum SettingsTab { Screen, Popup, Inputs, Remote, Apps, Backup, Usage }

/// <summary>Everything that isn't about one key or how keys look. Changes apply right away, like in the editor.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly SettingsPanel _content;
    private readonly List<(SettingsTab Tab, Button Button)> _tabs = [];

    public SettingsWindow(EditorSession session)
    {
        Title = "Dockhand settings";
        Width = 760;
        Height = 560;
        MinWidth = 600;
        MinHeight = 400;
        Background = Ui.Bg;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _content = new SettingsPanel(session);

        var nav = new StackPanel { Spacing = 4, Margin = new Thickness(12, 18) };
        foreach (var (tab, name) in new[]
        {
            (SettingsTab.Screen, "Screensaver and sleep"), (SettingsTab.Popup, "On-screen deck"), (SettingsTab.Inputs, "Other inputs"), (SettingsTab.Remote, "Phone remote"),
            (SettingsTab.Apps, "Connected apps"), (SettingsTab.Backup, "Backups"), (SettingsTab.Usage, "Usage"),
        })
        {
            var button = Ui.Button(name, "tab");
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Click += (_, _) => Show(tab);
            _tabs.Add((tab, button));
            nav.Children.Add(button);
        }
        var side = new Border { Width = 216, Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(0, 0, 1, 0), Child = nav };
        DockPanel.SetDock(side, Dock.Left);
        Content = new DockPanel { Children = { side, _content } };
        // Tunnelled, so a key that is being learned never also presses a button or closes the window.
        AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
        {
            if (_content.Capture(e.Key, e.KeyModifiers))
                e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
                Close();
        };
        Show(SettingsTab.Screen);
    }

    public void Show(SettingsTab tab)
    {
        foreach (var (t, button) in _tabs)
            button.Classes.Set("selected", t == tab);
        _content.Show(tab);
    }
}

/// <summary>The forms behind the settings window's tabs.</summary>
internal sealed class SettingsPanel(EditorSession session) : FormPanel(session)
{
    public void Show(SettingsTab tab)
    {
        _building = true;
        try
        {
            _panel.Children.Clear();
            if (tab != SettingsTab.Inputs)
                _inputsLoaded = false;
            var profile = _session.Document.Profile;
            switch (tab)
            {
                case SettingsTab.Screen: BuildScreen(); break;
                case SettingsTab.Popup: BuildPopup(profile); break;
                case SettingsTab.Inputs: BuildInputs(profile); break;
                case SettingsTab.Remote: BuildRemote(profile); break;
                case SettingsTab.Apps: BuildApps(profile); break;
                case SettingsTab.Backup: BuildBackup(profile); break;
                default: BuildUsage(profile); break;
            }
        }
        finally
        {
            _building = false;
        }
    }

    private void BuildScreen()
    {
        var screenCard = Section("Screensaver and sleep", "When nobody touches the deck. Any press ends the screensaver and does nothing else.");
        var screen = new SettingsEditor(_session.Catalog.ScreenFields, _session.ScreenValues());
        var preview = new Image { MaxWidth = 270, HorizontalAlignment = HorizontalAlignment.Center, Name = "ScreensaverPreview" };
        void ShowPreview() => preview.Source = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(
            Dockhand.Core.Runtime.DeckRuntime.ScreensaverPreview(_session.Document.Profile.Screen ?? new ScreenSettings(), DateTime.Now)));
        foreach (var field in _session.Catalog.ScreenFields)
        {
            if (field.Key == "screensaverImage")
                screenCard.Children.Add(preview);
            screenCard.Children.Add(FieldEditor(screen, field, v =>
            {
                _session.SetScreen(v);
                ShowPreview();
            }));
        }
        ShowPreview();
    }

    private void BuildPopup(Profile profile) =>
        SectionCard<PopupSettings>("On-screen deck", "Your keys in a small window at the corner of the screen, for when the deck is unplugged or out of reach. Press 1\u20139, move with the arrows, Enter to press, Tab for the next page, Esc to close. The tray menu opens it too.",
            profile.Popup, (p, v) => p.Popup = v, v => v.IsDefault);

    // ---- other inputs ----

    private List<InputBinding> _inputs = [];
    private int _listening = -1;
    private bool _inputsLoaded;

    private void SaveInputs() => _session.SetInputs(_inputs.Where(i => i.IsValid).ToList());

    /// <summary>One entry in the "acts as" list: a control and what is done to it.</summary>
    private IReadOnlyList<(string Text, string Control, int Index, string Kind)> Targets()
    {
        var list = new List<(string, string, int, string)>();
        for (var i = 0; i < _session.Keys; i++)
            list.Add(($"Key {i + 1}", "key", i, InputBinding.Press));
        for (var i = 0; i < _session.Buttons; i++)
            list.Add(($"Round button {i + 1}", "button", i, InputBinding.Press));
        for (var i = 0; i < 3; i++)
        {
            list.Add(($"Knob {i + 1} pressed", "knob", i, InputBinding.Press));
            list.Add(($"Knob {i + 1} turned left", "knob", i, InputBinding.TurnLeft));
            list.Add(($"Knob {i + 1} turned right", "knob", i, InputBinding.TurnRight));
        }
        return list;
    }

    private void BuildInputs(Profile profile)
    {
        if (!_inputsLoaded)
        {
            // Rows being edited (still without a shortcut) live only here, so keep them while the page is redrawn.
            _inputs = (profile.Inputs ?? []).Select(i => new InputBinding { Chord = i.Chord, Control = i.Control, Index = i.Index, Kind = i.Kind }).ToList();
            _inputsLoaded = true;
            _listening = -1;
        }
        var card = Section("Other inputs",
            "A macro pad, extra keyboard or USB knob can run your deck. Program its keys to send a shortcut such as Ctrl+Alt+Shift+F12 "
            + "(or F13 to F24 alone) and pick here which deck key, button or knob it stands for. Windows keeps these shortcuts from reaching other apps, "
            + "so use ones nothing else needs. Everything on that key (action, menu, style) comes from your deck, on whatever page is showing.");
        var targets = Targets();
        for (var at = 0; at < _inputs.Count; at++)
        {
            var row = at; // each row's handlers need their own copy
            var index = row;
            var input = _inputs[row];
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto,Auto"), Margin = new Thickness(0, 2) };
            var chord = new TextBlock
            {
                Text = _listening == row ? "Press the key on the pad\u2026" : string.IsNullOrWhiteSpace(input.Chord) ? "No shortcut yet" : input.Chord,
                Foreground = string.IsNullOrWhiteSpace(input.Chord) || _listening == row ? Ui.Amber : Ui.Text, VerticalAlignment = VerticalAlignment.Center,
                Name = "Chord_" + row,
            };
            var acts = new ComboBox { ItemsSource = targets.Select(t => t.Text).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 190, Margin = new Thickness(8, 0), Name = "Acts_" + row };
            acts.SelectedIndex = targets.ToList().FindIndex(t => string.Equals(t.Control, input.Control, StringComparison.OrdinalIgnoreCase) && t.Index == input.Index && t.Kind == input.Kind);
            acts.SelectionChanged += (_, _) =>
            {
                if (_building || acts.SelectedIndex < 0)
                    return;
                var t = targets[acts.SelectedIndex];
                (input.Control, input.Index, input.Kind) = (t.Control, t.Index, t.Kind);
                SaveInputs();
            };
            var learn = Ui.Button(_listening == row ? "Cancel" : "Learn", "ghost", "Then press the key on the pad or knob");
            learn.Name = "Learn_" + row;
            learn.Click += (_, _) =>
            {
                if (_listening == row)
                {
                    _listening = -1; // the shortcut stays cleared; pick again
                }
                else
                {
                    // Windows would swallow the shortcut before this window sees it, so release it first.
                    _listening = row;
                    input.Chord = null;
                    SaveInputs();
                }
                Dispatcher.UIThread.Post(() => Show(SettingsTab.Inputs));
            };
            var remove = Ui.Button("Remove", "ghost");
            remove.Name = "Remove_" + row;
            remove.Click += (_, _) =>
            {
                _inputs.RemoveAt(index);
                SaveInputs();
                Dispatcher.UIThread.Post(() => Show(SettingsTab.Inputs));
            };
            Grid.SetColumn(acts, 1);
            Grid.SetColumn(learn, 2);
            Grid.SetColumn(remove, 3);
            foreach (var c in new Avalonia.Controls.Control[] { chord, acts, learn, remove })
                grid.Children.Add(c);
            card.Children.Add(grid);
        }
        if (_inputs.Count == 0)
            card.Children.Add(new TextBlock { Text = "Nothing added yet.", Foreground = Ui.Dim });
        var add = Ui.Button("Add input", "primary", "A new row; then press Learn and hit the key on your pad");
        add.Name = "AddInput";
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) =>
        {
            _inputs.Add(new InputBinding { Control = "key", Index = Math.Min(_inputs.Count, Math.Max(_session.Keys - 1, 0)), Kind = InputBinding.Press });
            Dispatcher.UIThread.Post(() => Show(SettingsTab.Inputs));
        };
        card.Children.Add(add);
    }

    /// <summary>While "Learn" is on, takes the next key as the shortcut. True if the key was used up.</summary>
    public bool Capture(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers)
    {
        if (_listening < 0 || _listening >= _inputs.Count)
            return false;
        if (key == Avalonia.Input.Key.Escape)
        {
            _listening = -1;
            Dispatcher.UIThread.Post(() => Show(SettingsTab.Inputs));
            return true;
        }
        if (ChordCapture.Format(key, modifiers) is not { } chord)
            return true; // a modifier on its own: wait for the rest
        var input = _inputs[_listening];
        input.Chord = chord;
        _listening = -1;
        SaveInputs();
        Dispatcher.UIThread.Post(() => Show(SettingsTab.Inputs));
        return true;
    }

    private void BuildRemote(Profile profile)
    {
        var shown = profile.Remote is { Enabled: true };
        var remoteCard = SectionCard<RemoteSettings>("Phone remote", "Use the deck from a phone or another PC's browser on your home network.",
            profile.Remote, (p, v) => p.Remote = v, v => v.IsDefault,
            edited: () =>
            {
                // The link appears once the remote is on. Rebuild after the switch has finished its own event.
                if (_session.Document.Profile.Remote is { Enabled: true } != shown)
                    Dispatcher.UIThread.Post(() => Show(SettingsTab.Remote));
            });
        if (profile.Remote is { Enabled: true } remote)
        {
            var link = $"http://{RemoteServer.LanAddress() ?? "localhost"}:{remote.Port}/#{RemoteServer.LoadOrCreateToken(_session.Paths.DataDirectory)}";
            var box = new TextBox { Text = link, IsReadOnly = true, FontSize = 12 };
            var copy = Ui.Button("Copy link", "ghost", "Send it to your phone; anyone with this link on your network can press your keys");
            copy.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(_panel)?.Clipboard is { } clipboard)
                    await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, link);
            };
            remoteCard.Children.Add(Field("Link", box, "Keep it private: the part after # is the key. Saving turns the remote on within a second."));
            remoteCard.Children.Add(copy);
        }
    }

    private void BuildApps(Profile profile)
    {
        SectionCard<ConnectSettings>("Connected apps",
            "Other programs on this PC can add keys to your deck (see docs/CONNECT.md). They show up under their own name in the shelf, and each one needs your OK the first time.",
            profile.Connect, (p, v) => p.Connect = v, v => v.IsDefault);
        var list = Section("Allowed apps", "Removing an app takes its permission away at once. Its keys stay in your profile and show \u201CRemoved\u201D until you allow the app again.");
        list.Children.Add(new TextBlock { Text = "Asking Dockhand\u2026", Foreground = Ui.Dim });
        _ = FillAppsAsync(list);
    }

    private async Task FillAppsAsync(StackPanel list)
    {
        var apps = await _session.ConnectedAppsAsync();
        Dispatcher.UIThread.Post(() =>
        {
            list.Children.Clear();
            if (apps is null)
            {
                list.Children.Add(new TextBlock
                {
                    Text = "Dockhand is not running, so its allowed apps can't be shown or removed. Start it and open this page again.",
                    Foreground = Ui.Amber, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                });
                return;
            }
            if (apps.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = "No app is allowed to connect yet. When one asks, a window shows what it wants.", Foreground = Ui.Dim, TextWrapping = TextWrapping.Wrap });
                return;
            }
            foreach (var app in apps)
                list.Children.Add(AppRow(app, list));
        });
    }

    private Avalonia.Controls.Control AppRow(Dockhand.Core.Connect.ConnectAppInfo app, StackPanel list)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4) };
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = app.Name, Foreground = Ui.Text, FontWeight = FontWeight.SemiBold });
        text.Children.Add(new TextBlock
        {
            Text = $"{(app.Online ? "Connected" : "Not running")} \u00B7 {app.Actions} action{(app.Actions == 1 ? "" : "s")} \u00B7 {app.Keys} key{(app.Keys == 1 ? "" : "s")} on the deck now \u00B7 id {app.App}",
            Foreground = Ui.Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        var remove = Ui.Button("Remove", "ghost", "Take away this app's permission");
        remove.Name = "Remove_" + app.App;
        var armed = false;
        remove.Click += async (_, _) =>
        {
            if (!armed)
            {
                armed = true; // a second click confirms
                remove.Content = "Click again to remove";
                return;
            }
            remove.IsEnabled = false;
            await _session.RevokeAppAsync(app.App);
            list.Children.Clear();
            list.Children.Add(new TextBlock { Text = "Asking Dockhand\u2026", Foreground = Ui.Dim });
            await FillAppsAsync(list);
        };
        Grid.SetColumn(remove, 1);
        grid.Children.Add(text);
        grid.Children.Add(remove);
        return grid;
    }

    private void BuildBackup(Profile profile)
    {
        var backupCard = SectionCard<BackupSettings>("Backups", "A copy of the profile and its images after every change. Secrets are never included.",
            profile.Backup, (p, v) => p.Backup = v, v => v.IsDefault);
        var transfer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var export = Ui.Button("Export…", "ghost", "Save the profile and its images as one .dockhand file");
        var import = Ui.Button("Import…", "ghost", "Replace the profile with a .dockhand file; the current one is kept as a .bak");
        export.Click += async (_, _) => await ExportAsync();
        import.Click += async (_, _) => await ImportAsync();
        transfer.Children.Add(export);
        transfer.Children.Add(import);
        backupCard.Children.Add(transfer);
    }

    private StackPanel SectionCard<T>(string title, string note, T? current, Action<Profile, T?> assign, Func<T, bool> isDefault, Action? edited = null) where T : class, new()
    {
        var card = Section(title, note);
        var fields = SettingsSchema.ForSettings(typeof(T));
        var editor = new SettingsEditor(fields, EditorSession.SectionValues(current));
        foreach (var field in fields)
            card.Children.Add(FieldEditor(editor, field, v =>
            {
                _session.SetSection(v, assign, isDefault);
                edited?.Invoke();
            }));
        return card;
    }

    private void BuildUsage(Profile profile)
    {
        var stats = _session.Stats;
        var card = Section("Usage", stats is null
            ? "Dockhand counts presses on this PC to show which keys you never use. Nothing counted yet."
            : $"Presses counted since {stats.Since:d MMM yyyy}.");
        if (stats is null)
            return;
        var top = stats.Keys.Values.Where(e => e.Count > 0).Sum(e => e.Count);
        card.Children.Add(new TextBlock { Text = $"{top} presses in total", Foreground = Ui.Dim });
        var unused = PressStats.Unused(profile, stats).ToList();
        card.Children.Add(Ui.Label(unused.Count == 0 ? "Every key has been used" : $"Never pressed ({unused.Count})"));
        foreach (var (page, control, action, title) in unused.Take(12))
        {
            var name = _session.Catalog.Registry.Get(action)?.DisplayName ?? action;
            card.Children.Add(new TextBlock
            {
                Text = $"{page} · {Heading(control)} · {title ?? name}", Foreground = Ui.Text, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        if (unused.Count > 12)
            card.Children.Add(new TextBlock { Text = $"and {unused.Count - 12} more (Dockhand stats lists them all)", Foreground = Ui.Faint, FontSize = 12 });
    }

    private async Task ExportAsync()
    {
        if (TopLevel.GetTopLevel(_panel)?.StorageProvider is not { } storage)
            return;
        _session.SaveIfDirty();
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export profile",
            SuggestedFileName = $"dockhand-{DateTime.Now:yyyy-MM-dd}{ProfileArchive.Extension}",
            DefaultExtension = ProfileArchive.Extension,
            FileTypeChoices = [new FilePickerFileType("Dockhand profile") { Patterns = ["*" + ProfileArchive.Extension] }],
        });
        if (file?.TryGetLocalPath() is { } path)
            ProfileArchive.Export(File.ReadAllText(_session.Document.Path), path);
    }

    private async Task ImportAsync()
    {
        if (TopLevel.GetTopLevel(_panel)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import profile",
            FileTypeFilter = [new FilePickerFileType("Dockhand profile") { Patterns = ["*" + ProfileArchive.Extension] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            _session.Import(path);
    }
}
