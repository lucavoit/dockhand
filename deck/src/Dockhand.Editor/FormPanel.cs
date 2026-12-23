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

/// <summary>A scrolling form made of cards: what the inspector and the settings window share.</summary>
internal abstract partial class FormPanel : UserControl
{
    private static readonly (string Hex, string Name)[] Swatches =
        [("#f59e0b", "Amber"), ("#38bdf8", "Blue"), ("#34d399", "Green"), ("#a78bfa", "Violet"), ("#ef4444", "Red"), ("#f472b6", "Pink"), ("#e5e7eb", "White"), ("#64748b", "Gray")];

    protected readonly EditorSession _session;
    protected readonly StackPanel _panel = new() { Spacing = 14, Margin = new Thickness(22, 22, 22, 28) };

    /// <summary>True while the form is filled, when controls raise change events that aren't edits.</summary>
    protected bool _building;

    protected FormPanel(EditorSession session)
    {
        _session = session;
        Content = new ScrollViewer { Content = _panel };
    }

    /// <summary>Fills the form again after a control changed several settings at once.</summary>
    protected virtual void Reload()
    {
    }

    protected void AddHeading(string title, string kind)
    {
        var head = new StackPanel { Spacing = 2, Margin = new Thickness(2, 0, 0, 4) };
        head.Children.Add(Ui.Label(kind));
        head.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont });
        _panel.Children.Add(head);
    }

    /// <summary>While set, sections go into this open row instead of getting cards of their own.</summary>
    protected StackPanel? _into;

    private void AddCard(Avalonia.Controls.Control content)
    {
        if (_into is null)
            _panel.Children.Add(Ui.CardOf(content));
        else
            _into.Children.Add(content);
    }

    /// <summary>Adds a card to the panel and returns the stack to put its fields in.</summary>
    protected StackPanel Section(string? title, string? note = null)
    {
        var inner = new StackPanel { Spacing = 12 };
        if (title is not null || note is not null)
        {
            var head = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 2) };
            if (title is not null)
                head.Children.Add(Ui.Label(title));
            if (note is not null)
                head.Children.Add(new TextBlock { Text = note, Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            inner.Children.Add(head);
        }
        AddCard(inner);
        return inner;
    }

    protected Avalonia.Controls.Control FieldEditor(SettingsEditor editor, SettingField field, Action<System.Text.Json.JsonElement?> commit)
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
            case SettingKind.Text or SettingKind.List when field.Format == SettingFormat.Shortcut:
                input = ShortcutInput(editor.GetText(field), several: field.Kind == SettingKind.List, Apply);
                break;
            case SettingKind.Text when field.Format is SettingFormat.Folder or SettingFormat.File:
                input = PathInput(field, editor.GetText(field), Apply);
                break;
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
                    Dockhand.Actions.ShareNot.WorkflowSettings.ShareNotWorkflows => _session.Catalog.ShareNotWorkflows,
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
                var box = new TextBox { Text = editor.GetText(field), PlaceholderText = "#rrggbb", Width = 92, HorizontalAlignment = HorizontalAlignment.Left };
                var swatch = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), BorderBrush = Brush.Parse("#334059"), BorderThickness = new Thickness(1) };
                void Paint() => swatch.Background = Color.TryParse(box.Text, out var c) ? new SolidColorBrush(c) : Brushes.Transparent;
                Paint();
                box.TextChanged += (_, _) => { Paint(); Apply(box.Text); };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                row.Children.Add(swatch);
                row.Children.Add(box);
                foreach (var (hex, name) in Swatches)
                {
                    var preset = new Border
                    {
                        Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brush.Parse(hex),
                        BorderBrush = Brush.Parse("#33FFFFFF"), BorderThickness = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                    };
                    ToolTip.SetTip(preset, name);
                    preset.PointerReleased += (_, _) => box.Text = hex;
                    row.Children.Add(preset);
                }
                input = row;
                break;
            case SettingKind.Options when _session.Catalog.Options(field) is { } source:
                input = OptionsPicker(editor, field, source, commit);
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
        input.Name ??= "Field_" + field.Key;
        var stack = (StackPanel)Field(field.Label, input, field.Description);
        stack.Children.Add(error);
        return stack;
    }

    /// <summary>
    /// A dropdown with choices from an account, e.g. Toggl projects. Shows the saved choice at
    /// once and the rest when loaded; without a token it asks for one here.
    /// </summary>
    private StackPanel OptionsPicker(SettingsEditor editor, SettingField field, ISettingOptions source, Action<System.Text.Json.JsonElement?> commit)
    {
        var none = new SettingOption(source.NoneLabel, null, new Dictionary<string, System.Text.Json.Nodes.JsonNode?>());
        var id = editor.Get(field.Key)?.ToJsonString();
        var saved = id is null ? none : new SettingOption(
            editor.Get(source.NameKey)?.ToString() is { Length: > 0 } name ? name : id,
            source.ColorKey is { } colorKey ? editor.Get(colorKey)?.ToString() : null,
            source.Keys.ToDictionary(k => k, editor.Get));

        var combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<SettingOption>((option, _) => OptionView(option)),
        };
        var filling = false;
        void Fill(IReadOnlyList<SettingOption> options)
        {
            var match = options.FirstOrDefault(o => id is not null && o.Values.GetValueOrDefault(field.Key)?.ToJsonString() == id);
            // An archived project, or a list that couldn't be loaded: keep what the key has.
            List<SettingOption> items = match is null && id is not null ? [none, saved, .. options] : [none, .. options];
            filling = true;
            combo.ItemsSource = items;
            combo.SelectedItem = match ?? saved;
            filling = false;
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (_building || filling || combo.SelectedItem is not SettingOption option || ReferenceEquals(option, saved))
                return;
            editor.SetOption(source, option == none ? null : option);
            commit(editor.ToElement());
            // The colour field shows the new project's colour; not from inside the selection event.
            Avalonia.Threading.Dispatcher.UIThread.Post(Reload);
        };
        Fill([]);
        return AccountChoices(source, combo, Fill);
    }

    /// <summary>
    /// Puts what an account needs around a control with its choices: loading, problems, the token
    /// and a reload. <paramref name="fill"/> gets the choices each time they were loaded.
    /// </summary>
    protected static StackPanel AccountChoices(ISettingOptions source, Avalonia.Controls.Control choices, Action<IReadOnlyList<SettingOption>> fill)
    {
        var status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        void Say(string? text, bool problem = false)
        {
            status.Text = text;
            status.IsVisible = text is not null;
            status.Foreground = problem ? MainWindow.Warn : MainWindow.Faint;
        }

        var token = new TextBox { PasswordChar = '\u2022', PlaceholderText = source.TokenLabel, HorizontalAlignment = HorizontalAlignment.Stretch };
        var connect = Ui.Button("Connect", "primary");
        var tokenRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(connect, 2);
        tokenRow.Children.Add(token);
        tokenRow.Children.Add(connect);
        var tokenForm = new StackPanel { Spacing = 5 };
        tokenForm.Children.Add(tokenRow);
        tokenForm.Children.Add(new TextBlock { Text = source.TokenHelp, Foreground = MainWindow.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap });

        var reload = Ui.Button("Reload list", "ghost");
        var change = Ui.Button("Change token", "ghost");
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        links.Children.Add(reload);
        links.Children.Add(change);

        async Task Load(bool refresh)
        {
            tokenForm.IsVisible = !source.Connected;
            links.IsVisible = source.Connected;
            if (!source.Connected)
                return;
            Say("Loading\u2026");
            reload.IsEnabled = false;
            try
            {
                var options = await source.LoadAsync(refresh);
                fill(options);
                Say(options.Count == 0 ? "Nothing to choose from in this account." : null);
            }
            catch (Exception ex)
            {
                Say($"Couldn't load the list: {ex.Message}", problem: true);
            }
            finally
            {
                reload.IsEnabled = true;
            }
        }
        async Task Connect()
        {
            if (string.IsNullOrWhiteSpace(token.Text))
                return;
            connect.IsEnabled = false;
            Say("Connecting\u2026");
            try
            {
                await source.ConnectAsync(token.Text);
                token.Text = "";
                await Load(refresh: false);
            }
            catch (Exception ex)
            {
                Say(ex.Message, problem: true);
            }
            finally
            {
                connect.IsEnabled = true;
            }
        }

        connect.Click += async (_, _) => await Connect();
        token.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
                await Connect();
        };
        reload.Click += async (_, _) => await Load(refresh: true);
        change.Click += (_, _) => tokenForm.IsVisible = !tokenForm.IsVisible;

        _ = Load(refresh: false);

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(choices);
        stack.Children.Add(status);
        stack.Children.Add(tokenForm);
        stack.Children.Add(links);
        return stack;
    }

    protected static Avalonia.Controls.Control OptionView(SettingOption? option)
    {
        if (option is null)
            return new TextBlock();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        if (Color.TryParse(option.Color, out var color))
            row.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = option.Name, Foreground = option.Values.Count == 0 ? Ui.Dim : Ui.Text });
        return row;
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
    internal static Avalonia.Controls.Control? IconView(string value, double size, IBrush? color = null)
    {
        if (IconLibrary.Find(value) is { } entry)
        {
            var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(entry.PathData), Width = 24, Height = 24 };
            if (entry.IsBrand && IconLibrary.KeyColor(entry.Name) is { } brand)
            {
                path.Fill = color ?? new SolidColorBrush(Color.FromArgb(brand.Alpha, brand.Red, brand.Green, brand.Blue));
            }
            else
            {
                path.Stroke = color ?? Ui.Text;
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

    protected static Avalonia.Controls.Control Field(string label, Avalonia.Controls.Control input, string? help)
    {
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.Medium, FontSize = 13, Foreground = Ui.Text });
        stack.Children.Add(input);
        if (!string.IsNullOrWhiteSpace(help))
            stack.Children.Add(new TextBlock { Text = help, Foreground = MainWindow.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        return stack;
    }

    protected static string Heading(DeckControl c) => c.Type switch
    {
        ControlType.Key => $"Key {c.Index + 1}",
        ControlType.Button => $"Button {c.Index + 1}",
        _ => DeckLayout.Knob(c.Index) switch { { Wide: true } => "Big knob", { Column: 0 } => "Left knob", _ => "Right knob" },
    };
}
