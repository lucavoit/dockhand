using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Dockhand.Core.Actions;
using Control = Avalonia.Controls.Control;

namespace Dockhand.Editor;

/// <summary>Inputs that are more than a text box: recorded shortcuts, picked folders and files, folded parts.</summary>
internal abstract partial class FormPanel
{
    /// <summary>Folded parts the user opened. They stay open on the next key.</summary>
    private static readonly HashSet<string> Unfolded = [];

    /// <summary>A card that only shows its title until it is clicked.</summary>
    protected StackPanel Folded(string id, string title, string? note = null)
    {
        var inner = new StackPanel { Spacing = 12, Margin = new Thickness(0, 10, 0, 0) };
        if (note is not null)
            inner.Children.Add(new TextBlock { Text = note, Foreground = Ui.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var arrow = new ContentControl { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var head = Ui.Button("", "ghost");
        head.Name = "Fold_" + id;
        head.HorizontalAlignment = HorizontalAlignment.Stretch;
        head.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        head.Margin = new Thickness(-8, -4);
        head.Padding = new Thickness(8, 6);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 13.5, Foreground = Ui.Text });
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);
        head.Content = row;
        Avalonia.Automation.AutomationProperties.SetName(head, title);
        void Show()
        {
            inner.IsVisible = Unfolded.Contains(id);
            arrow.Content = IconView(inner.IsVisible ? "chevron-up" : "chevron-down", 16);
        }
        head.Click += (_, _) =>
        {
            if (!Unfolded.Remove(id))
                Unfolded.Add(id);
            Show();
        };
        Show();
        _panel.Children.Add(Ui.CardOf(new StackPanel { Children = { head, inner } }));
        return inner;
    }

    /// <summary>
    /// A shortcut, or several that run one after the other. Record listens for the next key press;
    /// typing stays possible for keys this keyboard doesn't have, such as F13.
    /// </summary>
    private StackPanel ShortcutInput(string text, bool several, Action<string?> apply)
    {
        var chords = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var rows = new StackPanel { Spacing = 6 };
        var recording = -1;
        void Save() => apply(string.Join(Environment.NewLine, chords));

        void Keep(int index, string chord)
        {
            recording = -1;
            if (index < chords.Count)
                chords[index] = chord;
            else
                chords.Add(chord);
            Save();
            Show();
        }

        Control Recorder(int index)
        {
            var title = new TextBlock { Text = "Press the keys now", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Name = "RecorderText" };
            var type = Ui.Link("Type it instead", "TypeShortcut");
            type.HorizontalAlignment = HorizontalAlignment.Center;
            var body = new StackPanel { Spacing = 2, Children = { title, new TextBlock { Text = "Esc cancels", Foreground = Ui.Dim, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }, type } };
            var box = new Border
            {
                Name = "Recorder", Focusable = true, Background = Ui.AmberSoft, BorderBrush = Ui.Amber, BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Child = body,
            };
            // Tunnelled: while recording, every key belongs to the shortcut, also Ctrl+Z, Tab and Enter.
            box.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (typing(body))
                    return;
                e.Handled = true;
                if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
                {
                    recording = -1;
                    Show();
                }
                else if (ChordCapture.Format(e.Key, e.KeyModifiers) is { } chord)
                {
                    Keep(index, chord);
                }
                else if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
                {
                    title.Text = "\u2026 and now the key";
                }
                else
                {
                    title.Text = "This key can't be used in a shortcut";
                }
            }, RoutingStrategies.Tunnel);
            type.Click += (_, _) =>
            {
                var typed = new TextBox { Name = "TypedShortcut", PlaceholderText = "Ctrl+Shift+M or F13", Text = chords.ElementAtOrDefault(index) };
                var wrong = new TextBlock { Foreground = Ui.Error, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };
                void Done()
                {
                    var value = (typed.Text ?? "").Trim();
                    if (recording != index || value.Length == 0)
                        return;
                    if (Problem(value) is { } problem)
                    {
                        (wrong.Text, wrong.IsVisible) = (problem, true);
                        return;
                    }
                    Keep(index, value);
                }
                typed.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                        Done();
                    else if (e.Key == Key.Escape)
                    {
                        recording = -1;
                        Show();
                    }
                };
                var use = Ui.Button("Use", "primary");
                use.Name = "UseTyped";
                use.Click += (_, _) => Done();
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
                Grid.SetColumn(use, 2);
                line.Children.Add(typed);
                line.Children.Add(use);
                body.Children.Clear();
                body.Children.Add(line);
                body.Children.Add(wrong);
                typed.Focus();
            };
            box.LostFocus += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (recording == index && box.IsLoaded && !box.IsKeyboardFocusWithin)
                {
                    recording = -1; // clicked elsewhere
                    Show();
                }
            });
            Avalonia.Threading.Dispatcher.UIThread.Post(() => box.Focus());
            return box;

            static bool typing(StackPanel body) => body.Children.OfType<Grid>().Any();
        }

        Button Record(string label, int index)
        {
            var record = Ui.Link(label, "Record_" + index, "Then press the keys");
            record.Click += (_, _) =>
            {
                recording = index;
                Show();
            };
            return record;
        }

        void Show()
        {
            rows.Children.Clear();
            for (var i = 0; i < chords.Count; i++)
            {
                var index = i;
                if (recording == i)
                {
                    rows.Children.Add(Recorder(i));
                    continue;
                }
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
                row.Children.Add(new Border
                {
                    Background = Brush.Parse("#0E121B"), BorderBrush = Brush.Parse("#263044"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 6), Child = KeyCaps(chords[i]), Name = "Shortcut_" + i,
                });
                var again = Record("Record", i);
                Grid.SetColumn(again, 1);
                row.Children.Add(again);
                var remove = Ui.Button("", "ghost", "Remove");
                remove.Name = "RemoveShortcut_" + i;
                remove.Content = IconView("x", 14);
                remove.Padding = new Thickness(7);
                remove.VerticalAlignment = VerticalAlignment.Center;
                Avalonia.Automation.AutomationProperties.SetName(remove, "Remove " + chords[i]);
                remove.Click += (_, _) =>
                {
                    chords.RemoveAt(index);
                    Save();
                    Show();
                };
                Grid.SetColumn(remove, 2);
                row.Children.Add(remove);
                rows.Children.Add(row);
            }
            if (recording == chords.Count)
                rows.Children.Add(Recorder(chords.Count));
            else if (chords.Count == 0)
                rows.Children.Add(Record("Record a shortcut", 0));
            else if (several && recording < 0)
                rows.Children.Add(Record("Add another, pressed after it", chords.Count));
        }
        Show();
        return rows;
    }

    /// <summary>Why a typed shortcut won't work, or null.</summary>
    internal static string? Problem(string chord)
    {
        try
        {
            return Dockhand.Actions.Desktop.WindowsInput.ParseChord(chord).Count == 0 ? "Type a shortcut such as Ctrl+Shift+M." : null;
        }
        catch (FormatException)
        {
            return "Dockhand doesn't know this key. Write it like Ctrl+Shift+M or F13.";
        }
    }

    private static WrapPanel KeyCaps(string chord)
    {
        var caps = new WrapPanel();
        foreach (var key in chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            caps.Children.Add(new Border
            {
                Background = Brush.Parse("#2A3346"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 5, 0),
                Child = new TextBlock { Text = key, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text },
            });
        return caps;
    }

    /// <summary>A path, with a button that opens the Windows dialog for it.</summary>
    private Grid PathInput(SettingField field, string current, Action<string?> apply)
    {
        var folder = field.Format == SettingFormat.Folder;
        var box = new TextBox { Text = current, Name = "Field_" + field.Key, PlaceholderText = folder ? "No folder" : null };
        box.TextChanged += (_, _) => apply(box.Text);
        var choose = Ui.Button(folder ? "Choose folder\u2026" : "Choose\u2026", "ghost");
        choose.Name = "Choose_" + field.Key;
        choose.Foreground = Ui.Amber;
        choose.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
                return;
            IReadOnlyList<IStorageItem> picked = folder
                ? await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = field.Label })
                : await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = field.Label });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path)
                box.Text = path;
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,Auto"), Name = "Path_" + field.Key };
        Grid.SetColumn(choose, 2);
        row.Children.Add(box);
        row.Children.Add(choose);
        return row;
    }
}
