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
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;

namespace Dockhand.Editor;

/// <summary>Right-hand panel: the selected control's action, title and settings form.</summary>
internal sealed class Inspector : UserControl
{
    private static readonly string[] Swatches = ["#f59e0b", "#38bdf8", "#34d399", "#a78bfa", "#ef4444", "#f472b6", "#e5e7eb", "#64748b"];

    private readonly EditorSession _session;
    private readonly MainWindow _window;
    private readonly StackPanel _panel = new() { Spacing = 14, Margin = new Thickness(22, 22, 22, 28) };
    private string? _shownFor;
    private bool _building;

    public Inspector(EditorSession session, MainWindow window)
    {
        _session = session;
        _window = window;
        Content = new ScrollViewer { Content = _panel };
    }

    private string SelectionKey => $"{_session.EditingDeckStyle}|{_session.Page}|{_session.Selected}|{_session.SelectedSlot?.Action}|{_session.Document.Pages.Count}|{_session.Live}|{_session.Revision}";

    public void RebuildIfSelectionChanged()
    {
        if (_shownFor != SelectionKey)
            Rebuild();
    }

    public void Rebuild()
    {
        _building = true;
        try
        {
            _shownFor = SelectionKey;
            _panel.Children.Clear();
            if (_session.EditingDeckStyle)
            {
                BuildDeckStyle();
                return;
            }
            var control = _session.Selected;
            var slot = _session.SelectedSlot;
            var reg = slot is null ? null : _session.Catalog.Registry.Get(slot.Action);

            AddHeading(Heading(control), $"{Kind(control)} \u00B7 {_session.Page}");
            var actionCard = Section(null);

            // Action picker
            var items = new List<ActionItem> { ActionItem.None };
            items.AddRange(_session.Catalog.For(control).OrderBy(r => r.Group).ThenBy(r => r.DisplayName).Select(r => new ActionItem(r)));
            if (slot is not null && reg is null)
                items.Add(new ActionItem(new DeckActionRegistration(slot.Action, typeof(object), slot.Action, "Unknown")));
            var picker = new ComboBox
            {
                ItemsSource = items,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemTemplate = new FuncDataTemplate<ActionItem>((item, _) => ItemView(item)),
                SelectedItem = items.FirstOrDefault(i => i.Id == slot?.Action) ?? ActionItem.None,
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (!_building && picker.SelectedItem is ActionItem item)
                    _session.SetAction(control, item.Id);
            };
            actionCard.Children.Add(Field("Action", picker, reg?.Description));
            if (slot is not null && _session.Stats is { } stats)
            {
                var entry = _session.StatsFor(control, slot.Action);
                actionCard.Children.Add(new TextBlock
                {
                    Text = entry is { Count: > 0 } e
                        ? $"Pressed {e.Count} time{(e.Count == 1 ? "" : "s")}, last {e.Last:d MMM HH:mm}"
                        : $"Not pressed since {stats.Since:d MMM}",
                    Foreground = MainWindow.Faint, FontSize = 12,
                });
            }

            if (slot is null)
            {
                actionCard.Children.Add(new TextBlock
                {
                    Text = control.Type == ControlType.Knob
                        ? "Pick what this knob does when you turn or press it."
                        : "Pick an action to put on this control.",
                    Foreground = MainWindow.Faint, TextWrapping = TextWrapping.Wrap,
                });
                return;
            }

            // Title: actions with their own "label" setting use that instead, unless the profile already has a title.
            var fields = _session.Catalog.Fields(slot.Action);
            var hasLabel = fields.Any(f => f.Key == "label");
            if (!hasLabel || slot.Title is not null)
            {
                var title = new TextBox { Text = slot.Title ?? "", PlaceholderText = "Optional" };
                title.TextChanged += (_, _) => { if (!_building) _session.SetTitle(control, title.Text); };
                actionCard.Children.Add(Field("Title", title, hasLabel ? "Used when Label below is empty." : "Shown while the action is loading."));
            }

            // Settings
            if (fields.Count > 0)
            {
                var settingsCard = Section("Settings");
                var editor = new SettingsEditor(fields, slot.Settings);
                foreach (var field in fields)
                    settingsCard.Children.Add(FieldEditor(editor, field, v => _session.SetSettings(control, v)));
            }

            // Appearance: only keys have a screen.
            if (control.Type == ControlType.Key)
            {
                var appearance = Section("Appearance", "Overrides the deck style for this key. Leave empty to use the deck style.");
                var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(slot.Style));
                foreach (var field in _session.Catalog.StyleFields)
                    appearance.Children.Add(FieldEditor(style, field, v => _session.SetStyle(control, v)));
            }

            // Actions
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
            var press = Ui.Button("Press now", "primary", "Run this action on the running deck");
            press.IsEnabled = _session.Live;
            press.Click += async (_, _) => await _session.PressAsync(control);
            var clear = Ui.Button("Clear", "ghost", "Remove the action from this control");
            clear.Click += (_, _) => _session.SetAction(control, null);
            buttons.Children.Add(press);
            buttons.Children.Add(clear);
            _panel.Children.Add(buttons);
        }
        finally
        {
            _building = false;
        }
    }

    private void BuildDeckStyle()
    {
        AddHeading("Deck settings", "All keys");
        var card = Section(null, "Font, text and background for every key. A key's own Appearance settings win.");
        var style = new SettingsEditor(_session.Catalog.StyleFields, EditorSession.StyleValues(_session.Document.Profile.Style));
        foreach (var field in _session.Catalog.StyleFields)
            card.Children.Add(FieldEditor(style, field, v => _session.SetDeckStyle(v)));

        var screenCard = Section("Screensaver and sleep", "When nobody touches the deck. Any press ends the screensaver and does nothing else.");
        var screen = new SettingsEditor(_session.Catalog.ScreenFields, _session.ScreenValues());
        foreach (var field in _session.Catalog.ScreenFields)
            screenCard.Children.Add(FieldEditor(screen, field, v => _session.SetScreen(v)));

        var profile = _session.Document.Profile;
        SectionCard<PopupSettings>("On-screen deck", "Your keys in a small window, for when the deck is unplugged or out of reach. The tray icon opens it too.",
            profile.Popup, (p, v) => p.Popup = v, v => v.IsDefault);
        var remoteCard = SectionCard<RemoteSettings>("Phone remote", "Use the deck from a phone or another PC's browser on your home network.",
            profile.Remote, (p, v) => p.Remote = v, v => v.IsDefault);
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

        BuildUsage(profile);
    }

    private StackPanel SectionCard<T>(string title, string note, T? current, Action<Profile, T?> assign, Func<T, bool> isDefault) where T : class, new()
    {
        var card = Section(title, note);
        var fields = SettingsSchema.ForSettings(typeof(T));
        var editor = new SettingsEditor(fields, EditorSession.SectionValues(current));
        foreach (var field in fields)
            card.Children.Add(FieldEditor(editor, field, v => _session.SetSection(v, assign, isDefault)));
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

    private void AddHeading(string title, string kind)
    {
        var head = new StackPanel { Spacing = 2, Margin = new Thickness(2, 0, 0, 4) };
        head.Children.Add(Ui.Label(kind));
        head.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont });
        _panel.Children.Add(head);
    }

    /// <summary>Adds a card to the panel and returns the stack to put its fields in.</summary>
    private StackPanel Section(string? title, string? note = null)
    {
        var inner = new StackPanel { Spacing = 14 };
        if (title is not null || note is not null)
        {
            var head = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 2) };
            if (title is not null)
                head.Children.Add(Ui.Label(title));
            if (note is not null)
                head.Children.Add(new TextBlock { Text = note, Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            inner.Children.Add(head);
        }
        _panel.Children.Add(Ui.CardOf(inner));
        return inner;
    }

    private Avalonia.Controls.Control FieldEditor(SettingsEditor editor, SettingField field, Action<System.Text.Json.JsonElement?> commit)
    {
        var error = new TextBlock { Foreground = MainWindow.Warn, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        void Apply(string? text)
        {
            // Controls can echo their initial value after the form is built; only real edits count.
            if (_building || (text ?? "") == editor.GetText(field))
                return;
            var message = editor.SetText(field, text);
            error.Text = message ?? "";
            error.IsVisible = message is not null;
            if (message is null)
                commit(editor.ToElement());
        }

        Avalonia.Controls.Control input;
        switch (field.Kind)
        {
            case SettingKind.Toggle:
                var toggle = new ToggleSwitch { IsChecked = editor.GetBool(field), OnContent = "On", OffContent = "Off" };
                toggle.IsCheckedChanged += (_, _) =>
                {
                    if (_building)
                        return;
                    editor.SetBool(field, toggle.IsChecked == true);
                    commit(editor.ToElement());
                };
                input = toggle;
                break;
            case SettingKind.Choice:
                var choices = field.Choices.SelectMany(c => c switch
                {
                    ChoicesAttribute.Pages => _session.Document.Pages,
                    ChoicesAttribute.Fonts => KeyCanvas.InstalledFonts(),
                    _ => [c],
                }).Distinct().ToList();
                var current = editor.GetText(field);
                if (current.Length > 0 && !choices.Contains(current))
                    choices.Insert(0, current);
                // Optional choices (no default) can be reset to "use the default".
                const string Default = "Default";
                if (field.Default is null)
                    choices.Insert(0, Default);
                var combo = new ComboBox
                {
                    ItemsSource = choices,
                    SelectedItem = current.Length > 0 ? current : field.Default is null ? Default : null,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                if (field.Choices.Contains(ChoicesAttribute.Fonts))
                    combo.ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock
                    {
                        Text = name,
                        FontFamily = name is null or Default ? FontFamily.Default : new FontFamily(name),
                    });
                combo.SelectionChanged += (_, _) => Apply(combo.SelectedItem as string is Default ? "" : combo.SelectedItem as string);
                input = combo;
                break;
            case SettingKind.Color:
                var box = new TextBox { Text = editor.GetText(field), PlaceholderText = "#rrggbb", Width = 110, HorizontalAlignment = HorizontalAlignment.Left };
                var swatch = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), BorderBrush = Brush.Parse("#334059"), BorderThickness = new Thickness(1) };
                void Paint() => swatch.Background = Color.TryParse(box.Text, out var c) ? new SolidColorBrush(c) : Brushes.Transparent;
                Paint();
                box.TextChanged += (_, _) => { Paint(); Apply(box.Text); };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(swatch);
                row.Children.Add(box);
                foreach (var hex in Swatches)
                {
                    var preset = new Border
                    {
                        Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brush.Parse(hex),
                        BorderBrush = Brush.Parse("#33FFFFFF"), BorderThickness = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                    };
                    ToolTip.SetTip(preset, hex);
                    preset.PointerReleased += (_, _) => box.Text = hex;
                    row.Children.Add(preset);
                }
                input = row;
                break;
            case SettingKind.Icon:
                input = IconPicker(editor.GetText(field), Apply);
                break;
            case SettingKind.Multiline:
            case SettingKind.List:
            case SettingKind.Json:
                var multi = new TextBox
                {
                    Text = editor.GetText(field),
                    AcceptsReturn = true,
                    TextWrapping = field.Kind == SettingKind.Json ? TextWrapping.NoWrap : TextWrapping.Wrap,
                    MinHeight = field.Kind == SettingKind.Json ? 110 : 64,
                    PlaceholderText = field.Kind == SettingKind.List ? "One per line" : null,
                    FontFamily = field.Kind == SettingKind.Json ? new FontFamily("Cascadia Mono, Consolas, monospace") : FontFamily.Default,
                };
                multi.TextChanged += (_, _) => Apply(multi.Text);
                input = multi;
                break;
            default:
                var text = new TextBox { Text = editor.GetText(field), PlaceholderText = field.Default is null ? null : "" };
                if (field.Kind is SettingKind.Integer or SettingKind.Number)
                {
                    text.Width = 120;
                    text.HorizontalAlignment = HorizontalAlignment.Left;
                }
                text.TextChanged += (_, _) => Apply(text.Text);
                input = text;
                break;
        }
        var stack = (StackPanel)Field(field.Label, input, field.Description);
        stack.Children.Add(error);
        return stack;
    }

    /// <summary>
    /// The icon field: a preview, the current name or file, and a flyout to search the built-in
    /// icons or pick an image file.
    /// </summary>
    private Avalonia.Controls.Control IconPicker(string current, Action<string?> apply)
    {
        var preview = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = Ui.Raised,
            BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
        };
        var caption = new TextBlock { Foreground = Ui.Dim, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 };
        void Show(string value)
        {
            preview.Child = IconView(value, 26);
            caption.Text = value.Length == 0 ? "No icon" : IconLibrary.Find(value) is { } e ? e.Title : System.IO.Path.GetFileName(value);
            ToolTip.SetTip(caption, value.Length == 0 ? null : value);
        }
        Show(current);

        var choose = Ui.Button("Choose…", "ghost");
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        choose.Flyout = flyout;

        var brands = IconLibrary.Find(current)?.IsBrand == true;
        var search = new TextBox { Width = 340 };
        var grid = new WrapPanel { Width = 340 };
        var count = new TextBlock { Foreground = Ui.Faint, FontSize = 11.5 };
        var iconsTab = Ui.Button("Icons", "tab");
        var brandsTab = Ui.Button("Brands", "tab");
        void Fill()
        {
            iconsTab.Classes.Set("selected", !brands);
            brandsTab.Classes.Set("selected", brands);
            search.PlaceholderText = brands ? "Search 3,500 brands: spotify, discord, obs…" : "Search 2,500 icons: mic, play, folder…";
            grid.Children.Clear();
            var results = IconLibrary.Search(search.Text, 80, brands);
            count.Text = results.Count == 0 ? "No icons match." : results.Count == 80 ? "Showing the first 80 matches." : $"{results.Count} icons";
            foreach (var entry in results)
            {
                var b = new Button { Content = IconView(entry.Name, 22), Width = 42, Height = 42, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4) };
                b.Classes.Add("ghost");
                ToolTip.SetTip(b, entry.IsBrand ? entry.Title : entry.Name);
                var name = entry.Name;
                b.Click += (_, _) => { Show(name); apply(name); flyout.Hide(); };
                grid.Children.Add(b);
            }
        }
        search.TextChanged += (_, _) => Fill();
        iconsTab.Click += (_, _) => { brands = false; Fill(); };
        brandsTab.Click += (_, _) => { brands = true; Fill(); };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        tabs.Children.Add(iconsTab);
        tabs.Children.Add(brandsTab);

        var file = Ui.Button("Image file…", "ghost", "A PNG or JPEG from your PC");
        file.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
                return;
            var picked = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "Key image",
                AllowMultiple = false,
                FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif"] }],
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
            {
                Show(path);
                apply(path);
                flyout.Hide();
            }
        };
        var none = Ui.Button("No icon", "ghost");
        none.Click += (_, _) => { Show(""); apply(""); flyout.Hide(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(file);
        actions.Children.Add(none);

        var body = new StackPanel { Spacing = 10, Margin = new Thickness(2) };
        body.Children.Add(tabs);
        body.Children.Add(search);
        body.Children.Add(new ScrollViewer { Content = grid, MaxHeight = 300 });
        body.Children.Add(count);
        body.Children.Add(actions);
        flyout.Content = body;
        flyout.Opened += (_, _) => { if (grid.Children.Count == 0) Fill(); search.Focus(); };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(preview);
        row.Children.Add(caption);
        row.Children.Add(choose);
        return row;
    }

    /// <summary>A built-in icon as crisp vector strokes, or a small image for a file, or nothing.</summary>
    private static Avalonia.Controls.Control? IconView(string value, double size)
    {
        if (IconLibrary.Find(value) is { } entry)
        {
            var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(entry.PathData), Width = 24, Height = 24 };
            if (entry.IsBrand && IconLibrary.KeyColor(entry.Name) is { } brand)
            {
                path.Fill = new SolidColorBrush(Color.FromArgb(brand.Alpha, brand.Red, brand.Green, brand.Blue));
            }
            else
            {
                path.Stroke = Ui.Text;
                path.StrokeThickness = 2;
                path.StrokeLineCap = PenLineCap.Round;
                path.StrokeJoin = PenLineJoin.Round;
            }
            return new Viewbox { Child = new Canvas { Width = 24, Height = 24, Children = { path } }, Width = size, Height = size };
        }
        if (value.Length > 0 && File.Exists(value))
        {
            try
            {
                using var stream = File.OpenRead(value);
                return new Image { Source = new Avalonia.Media.Imaging.Bitmap(stream), Width = size, Height = size };
            }
            catch (Exception)
            {
                return null;
            }
        }
        return null;
    }

    private static Avalonia.Controls.Control Field(string label, Avalonia.Controls.Control input, string? help)
    {
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.Medium, FontSize = 13, Foreground = Ui.Text });
        stack.Children.Add(input);
        if (!string.IsNullOrWhiteSpace(help))
            stack.Children.Add(new TextBlock { Text = help, Foreground = MainWindow.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        return stack;
    }

    private static Avalonia.Controls.Control ItemView(ActionItem? item)
    {
        // Avalonia asks for the view of "nothing" while a list is rebuilt or its selection is cleared.
        if (item is null)
            return new TextBlock();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = item.Name });
        if (item.Group is { } g)
            row.Children.Add(new TextBlock { Text = g, Foreground = MainWindow.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static string Heading(DeckControl c) => c.Type switch
    {
        ControlType.Key => $"Key {c.Index + 1}",
        ControlType.Button => $"Button {c.Index + 1}",
        _ => DeckLayout.Knob(c.Index) switch { { Wide: true } => "Big knob", { Column: 0 } => "Left knob", _ => "Right knob" },
    };

    private static string Kind(DeckControl c) => c.Type switch
    {
        ControlType.Key => "Display key",
        ControlType.Button => "Button under the keys",
        _ => "Turn and press",
    };

    private sealed record ActionItem(string? Id, string Name, string? Group)
    {
        public static readonly ActionItem None = new(null, "Nothing", null);

        public ActionItem(DeckActionRegistration r) : this(r.Id, r.DisplayName, r.Group)
        {
        }

        public override string ToString() => Name;
    }
}
