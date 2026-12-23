using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Dockhand.Core.Configuration;
using Control = Avalonia.Controls.Control;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>
/// Getting started, in seven short steps over the editor: the dock, a starter layout, the first key,
/// using Dockhand without the dock, and an extra pad. It opens by itself on the very first start only;
/// the ? in the header opens it again. What it sets up are ordinary edits, so Undo takes them back.
/// </summary>
internal sealed class Wizard : Panel
{
    internal enum Step { Welcome, Dock, Layout, Key, Screen, Pad, Done }

    private static readonly string[] Names = ["Welcome", "Your dock", "Starter layout", "Place a key", "Without a dock", "Extra pad", "All set"];
    private static readonly (string Action, string Icon, string Name, string? Settings)[] Tiles =
    [
        ("audio.mute", "volume-x", "Mute", null), ("system.screenshot", "scissors", "Screenshot", null),
        ("system.launch", "calculator", "Calculator", """{ "path": "calc.exe", "label": "Calculator", "icon": "calculator" }"""),
    ];
    private static readonly int[] PadSides = [3, 4, 5];

    private readonly EditorSession _session;
    private readonly bool _firstRun;
    private readonly Action _start;
    private readonly StackPanel _rail = new() { Spacing = 4 };
    private readonly ContentControl _body = new() { VerticalContentAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button _back = Ui.Button("Back", "ghost");
    private readonly Button _next = Ui.Button("Next", "primary");
    private readonly Canvas _dragLayer = new() { IsHitTestVisible = false };

    // What was chosen so far. Going back and choosing again replaces it.
    private string? _layout;
    private string? _layoutPage;
    private string? _appliedLayout;
    private int? _keyIndex;
    private string? _placed;
    private bool? _wantsPad;
    private int _padSide = 4;
    private string? _padChord;
    private string? _padPage;

    private string? _dockState;
    private TextBlock? _message;
    private TextBlock? _padMessage;
    private Control? _target;
    private bool _dragged;

    public Wizard(EditorSession session, bool firstRun, Action start)
    {
        (_session, _firstRun, _start) = (session, firstRun, start);
        _layout = firstRun ? StarterLayout.All[0].Id : null;
        Name = "Wizard";
        Background = Brush.Parse("#D005070B");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        _back.Name = "WizardBack";
        _next.Name = "WizardNext";
        foreach (var button in new[] { _back, _next })
            (button.Padding, button.FontSize) = (new Thickness(20, 10), 14);
        _back.Background = Ui.Raised;
        _back.Click += (_, _) => Go(At - 1);
        _next.Click += (_, _) => Forward();

        var skip = Ui.Button("Skip the wizard", "ghost", "Close this. The ? at the top right opens it again.");
        skip.Name = "WizardSkip";
        skip.Padding = new Thickness(6, 5);
        skip.Click += (_, _) => Closed?.Invoke();
        _skip = skip;

        Control logo = typeof(Wizard).Assembly.GetManifestResourceStream("dockhand-logo.png") is { } png
            ? new Image { Source = new Bitmap(png), Height = 24, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16) }
            : Heading("Dockhand");
        DockPanel.SetDock(logo, Dock.Top);
        DockPanel.SetDock(skip, Dock.Bottom);
        var side = new Border
        {
            Background = Ui.Surface, BorderBrush = Ui.LineSoft, BorderThickness = new Thickness(0, 0, 1, 0), CornerRadius = new CornerRadius(20, 0, 0, 20),
            Padding = new Thickness(20, 24, 16, 18), Child = new DockPanel { Children = { logo, skip, _rail } },
        };
        var foot = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_next, Dock.Right);
        foot.Children.Add(_back);
        foot.Children.Add(_next);
        var main = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(30, 28, 30, 24) };
        main.Children.Add(_body);
        Grid.SetRow(foot, 1);
        main.Children.Add(foot);
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*"), Children = { side, main } };
        Grid.SetColumn(main, 1);
        Children.Add(new Border
        {
            Width = 880, Height = 550, Background = Ui.Card, BorderBrush = Brush.Parse("#2A3346"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(21),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, BoxShadow = BoxShadows.Parse("0 30 80 0 #B0000000"),
            Child = columns,
        });
        Children.Add(_dragLayer);

        // Tunnelled, so a pad's shortcut is heard wherever the focus is and does nothing else.
        AddHandler(KeyDownEvent, (_, e) => e.Handled = HearPad(e.Key, e.KeyModifiers), RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) =>
        {
            _session.Changed += OnSessionChanged;
            Focus(_next);
        };
        DetachedFromVisualTree += (_, _) => _session.Changed -= OnSessionChanged;
        Show();
    }

    private readonly Button _skip;

    public Step At { get; private set; }

    /// <summary>Raised when the wizard is finished or skipped.</summary>
    public event Action? Closed;

    /// <summary>The page to show once the wizard is closed: the one it made, if any.</summary>
    public string? ResultPage => _layoutPage;

    // ---- moving on ----

    private void Forward()
    {
        switch (At)
        {
            case Step.Layout:
                ApplyLayout();
                break;
            case Step.Pad:
                ApplyPad();
                break;
            case Step.Done:
                Closed?.Invoke();
                return;
        }
        Go(At + 1);
    }

    private void Go(Step step)
    {
        At = step;
        Show();
        Focus(At == Step.Key && !_next.IsEnabled ? _firstTile : _next);
    }

    private static void Focus(Control? control) => Dispatcher.UIThread.Post(() => control?.Focus());

    private void ApplyLayout()
    {
        if (_layout == _appliedLayout)
            return;
        if (StarterLayout.All.FirstOrDefault(l => l.Id == _layout) is { } layout)
        {
            _layoutPage = _session.ApplyStarter(layout, _firstRun, _layoutPage);
        }
        else if (_layoutPage is { } page) // back to keeping the own layout
        {
            _session.SelectPage(page);
            _session.DeletePage();
            _layoutPage = null;
        }
        (_appliedLayout, _keyIndex, _placed) = (_layout, null, null);
    }

    private void ApplyPad()
    {
        if (_wantsPad != true)
        {
            if (_padPage is { } unwanted && _session.Document.Profile.Pages.ContainsKey(unwanted))
            {
                _session.SelectPage(unwanted);
                _session.DeletePage();
            }
            _padPage = null;
        }
        else
        {
            if (_padPage is { } page && _session.Document.Profile.Pages.ContainsKey(page))
                _session.SelectPage(page);
            else
                _padPage = _session.AddPad();
            _session.SetPadShape(_padSide, _padSide, 0);
            _session.SetChord(DeckControl.Key(0), InputBinding.Press, _padChord);
        }
        ShowDeckPage();
    }

    /// <summary>Back to the page the wizard works on; a pad's page has no pictures to show.</summary>
    private void ShowDeckPage() => _session.SelectPage(_layoutPage ?? (_session.OnPad || _session.OnSaver ? _session.HomePage : _session.Page));

    private void OnSessionChanged()
    {
        // The dock was plugged in or pulled out, or Dockhand was started.
        if (At == Step.Dock && _dockState != DockState)
            Show();
    }

    private string DockState => $"{_session.Live}|{_session.Device}";

    private bool HasDock => _session.Device is not null;

    // ---- drawing ----

    private void Show()
    {
        (_target, _message, _padMessage, _firstTile, _dragged) = (null, null, null, null, false);
        _rail.Children.Clear();
        for (var i = 0; i < Names.Length; i++)
            _rail.Children.Add(RailStep(i));
        _back.IsVisible = At != Step.Welcome;
        _skip.IsVisible = At != Step.Done;
        _next.IsEnabled = true;
        _next.Content = At switch
        {
            Step.Welcome => "Start",
            Step.Dock when !HasDock => "Continue without a dock",
            Step.Done => "Open the editor",
            _ => "Next",
        };
        _body.Content = At switch
        {
            Step.Welcome => Welcome(),
            Step.Dock => Dock_(),
            Step.Layout => Layout_(),
            Step.Key => Key_(),
            Step.Screen => Screen_(),
            Step.Pad => Pad_(),
            _ => Done_(),
        };
    }

    private Control RailStep(int index)
    {
        var (done, current) = (index < (int)At, index == (int)At);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, Height = 32,
            Children =
            {
                new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(done ? 0 : 2),
                    BorderBrush = current ? Ui.Amber : Ui.Line, Background = done ? Ui.Ok : Brushes.Transparent,
                    Child = new TextBlock
                    {
                        Text = done ? "✓" : $"{index + 1}", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = done ? Ui.Bg : current ? Ui.Amber : Ui.Dim,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                },
                new TextBlock { Text = Names[index], FontSize = 13.5, Foreground = current ? Ui.Text : Ui.Dim, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        if (current)
            AutomationProperties.SetName(row, $"Step {index + 1} of {Names.Length}: {Names[index]}");
        return row;
    }

    private Control Welcome() => Page("Let's get you set up",
        "A few short steps, about a minute. You can skip at any time and change everything later in the editor.",
        List("Check that your dock is found", "Pick a starter layout", "Learn the one gesture you need: drag a tile onto a key", "See how to use Dockhand without the dock"));

    private Control Dock_()
    {
        _dockState = DockState;
        _message = Message();
        var right = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        if (_session.Device is { } device)
        {
            right.Children.Add(Pill("Found and working", Ui.Ok, "#2234D399"));
            var name = device.Split(" (");
            right.Children.Add(new TextBlock { Text = name[0], FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (name.Length > 1)
                right.Children.Add(Note(name[1].TrimEnd(')')));
            right.Children.Add(Action("Light up all keys", "WizardTest", async () =>
                Say(await _session.LightTestAsync() ? "Every key should show its number now." : "The dock didn't answer. Unplug it and plug it in again.", Ui.Ok)));
            right.Children.Add(_message);
            return Page("Your dock", "Dockhand found it, and it answers.", Two(Deck(), right));
        }
        right.Children.Add(Pill(_session.Live ? "No dock connected" : "Dockhand isn't running", Ui.Amber, "#22F59E0B"));
        if (_session.Live)
        {
            right.Children.Add(Note("Plug it in with its USB cable. If it is plugged in, quit the Stream Dock software: only one program can use the dock at a time."));
            right.Children.Add(Action("Check again", "WizardCheck", async () =>
            {
                await _session.FindDeckAsync();
                if (!HasDock)
                    Say("Still no dock. You can carry on without it.", Ui.Amber);
            }));
        }
        else
        {
            right.Children.Add(Note("The part that talks to the dock runs in the background. Start it, then this page looks for your dock."));
            right.Children.Add(Action("Start Dockhand", "WizardStart", () =>
            {
                _start();
                Say("Starting…", Ui.Dim);
                return Task.CompletedTask;
            }));
        }
        right.Children.Add(_message);
        return Page("No dock found", "That's fine. Dockhand works without one, and uses the dock as soon as you plug it in.", Two(Deck(), right));
    }

    private Control Layout_()
    {
        var cards = new List<Control>();
        if (!_firstRun)
            cards.Add(Card("keep", "Keep mine", "Nothing changes.", new Viewbox { Child = DeckOf(OwnImage), MaxHeight = 96 }, _layout is null, () => _layout = null));
        foreach (var layout in StarterLayout.All)
        {
            var page = layout.Page;
            var picture = new Viewbox { Child = DeckOf(i => i < page.Keys.Count ? _session.Catalog.Preview(page.Keys[i], _session.Document.Profile.Style) : null), MaxHeight = 96 };
            cards.Add(Card(layout.Id, layout.Name, layout.Text, picture, _layout == layout.Id, () => _layout = layout.Id));
        }
        return Page("Pick a starter layout",
            !_firstRun ? "A starter layout becomes a new page. Your own pages stay as they are."
                : HasDock ? "It goes onto your dock when you press Next. You can change every key afterwards."
                : "It is on your dock as soon as you plug it in. You can change every key afterwards.", SideBySide(cards));
    }

    private Control Key_()
    {
        ShowDeckPage();
        _keyIndex ??= _session.FirstEmptyKey;
        _message = Message();
        if (_keyIndex is not { } index)
            return Page("Place your first key", "Every key on this page is taken, so there is nothing to practise on here.",
                Two(Deck(), new TextBlock
                {
                    Text = "In the editor, drag a tile from the shelf at the bottom onto any key. Drop it on the top half for the display, the bottom half for the press, or the middle for both.",
                    TextWrapping = TextWrapping.Wrap, Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center,
                }));

        var shelf = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var tile in Tiles)
        {
            var button = Tile(tile.Icon, tile.Name, () => Place(tile.Action, tile.Name, tile.Settings));
            button.Name = "WizardTile_" + tile.Action;
            _firstTile ??= button;
            shelf.Children.Add(button);
        }
        if (_placed is not null)
            Say("Nice. That is all there is to it.", Ui.Ok);
        _next.IsEnabled = _placed is not null;
        var right = new StackPanel
        {
            Spacing = 14, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border { Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = shelf, HorizontalAlignment = HorizontalAlignment.Left },
                _message,
                Note("In the editor, click a key to change what it shows or does. The shelf there has many more tiles."),
            },
        };
        return Page("Place your first key", "This is the one gesture to learn. Take a tile from the shelf and drop it on the glowing key.", Two(Deck(index), right));
    }

    private Button? _firstTile;

    private void Place(string action, string name, string? settings)
    {
        if (_keyIndex is not { } index)
            return;
        ShowDeckPage();
        var key = DeckControl.Key(index);
        _session.Clear(key);
        _session.SetAction(key, action);
        if (settings is not null)
            _session.SetSettings(key, System.Text.Json.JsonDocument.Parse(settings).RootElement);
        _session.Select(key);
        _placed = name;
        Show();
        Focus(_next);
    }

    private Control Screen_()
    {
        var tray = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Strong("The tray icon"),
                Note("It sits near the clock, perhaps behind the ^ arrow. While no dock is plugged in, a click opens the on-screen deck. With a dock, right-click it."),
                TrayPicture(),
            },
        };
        var chord = (_session.Document.Profile.Popup ?? new PopupSettings()).Hotkey;
        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var part in (chord ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            keys.Children.Add(KeyCap(part));
        var shortcut = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Strong("The shortcut"),
                chord is { Length: > 0 } ? keys : Note("You have none right now. Settings, On-screen deck sets one."),
                Note("Opens the same keys on your screen, from anywhere. Use the mouse, the arrow keys or 1 to 9."),
                new Border { Child = Deck(), MaxWidth = 210, HorizontalAlignment = HorizontalAlignment.Left },
            },
        };
        return Page("Using Dockhand without the dock", HasDock ? "Away from your desk, or the dock unplugged? Two ways to the same keys." : "Two ways to your keys while no dock is plugged in.", Two(tray, shortcut));
    }

    private Control Pad_()
    {
        const string title = "Do you use an extra pad?";
        const string text = "A macro pad or a second keyboard whose keys send shortcuts. Dockhand gives it a page of its own.";
        if (_wantsPad is null or false)
        {
            return Page(title, text, SideBySide(
            [
                Card("yes", "Yes, set one up", "Takes about 20 seconds.", null, false, () => _wantsPad = true),
                Card("no", "No, not now", "Add one later with + Pad at the top.", null, _wantsPad == false, () => _wantsPad = false),
            ]));
        }
        var sides = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var side in PadSides)
        {
            var button = Ui.Button($"{side} × {side}", "tab");
            button.Name = $"WizardPad{side}";
            button.Classes.Set("selected", side == _padSide);
            button.Click += (_, _) =>
            {
                _padSide = side;
                Show();
            };
            sides.Children.Add(button);
        }
        _padMessage = new TextBlock
        {
            Name = "WizardHeard", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Text = _padChord is null ? "Press the first key on your pad…" : $"Heard {_padChord}. That is pad key 1.", Foreground = _padChord is null ? Ui.Dim : Ui.Text,
        };
        var none = Ui.Link("I don't have one after all", "WizardNoPad");
        none.Click += (_, _) =>
        {
            (_wantsPad, _padChord) = (false, null);
            Show();
        };
        var left = new StackPanel
        {
            Spacing = 12, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Note("Size of the pad"), sides,
                new Border
                {
                    BorderBrush = _padChord is null ? Ui.Line : Ui.Ok, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 16), Child = _padMessage,
                },
                Note("You set the other keys, another size and knobs in the editor, on the pad's own page."),
                none,
            },
        };
        var keys = new UniformGrid { Columns = _padSide, Rows = _padSide };
        for (var i = 0; i < _padSide * _padSide; i++)
        {
            var heard = i == 0 && _padChord is not null;
            keys.Children.Add(new Border
            {
                Width = 48, Height = 48, Margin = new Thickness(4), CornerRadius = new CornerRadius(9), Background = Brush.Parse("#10141E"),
                BorderBrush = heard ? Ui.Ok : Brush.Parse("#232B3B"), BorderThickness = new Thickness(heard ? 2 : 1),
                Child = heard ? new TextBlock { Text = "1", FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
            });
        }
        return Page(title, text, Two(left, new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = Body(keys) }));
    }

    /// <summary>While the pad step waits: takes the shortcut the pad sent. True if the key press was used.</summary>
    private bool HearPad(Key key, KeyModifiers modifiers)
    {
        if (At != Step.Pad || _wantsPad != true || ChordCapture.Format(key, modifiers) is not { } chord)
            return false;
        // Windows takes the shortcut away from every other app, so a plain letter would be gone from the keyboard.
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0 && key is < Key.F13 or > Key.F24)
        {
            if (key is Key.Tab or Key.Enter or Key.Space)
                return false; // moving through this page with the keyboard
            SayPad($"That sent {chord}, which your keyboard needs too. Set the pad's key to something like Ctrl+Alt+Shift+F12, then press it again.");
            return true;
        }
        if (Taken(chord))
        {
            SayPad($"{chord} is in use in Dockhand already. Set the pad's key to another shortcut, then press it again.");
            return true;
        }
        _padChord = chord;
        Show();
        Focus(_next);
        return true;
    }

    private bool Taken(string chord)
    {
        bool Same(string? other) => string.Equals(other?.Replace(" ", ""), chord, StringComparison.OrdinalIgnoreCase);
        var profile = _session.Document.Profile;
        var own = _padPage is { } page ? profile.Pages.GetValueOrDefault(page)?.Keys.FirstOrDefault()?.Chord : null;
        return Same((profile.Popup ?? new PopupSettings()).Hotkey) || (!Same(own) && profile.AllInputs().Any(i => Same(i.Chord)));
    }

    private Control Done_()
    {
        var done = new List<string>
        {
            HasDock ? $"Your dock works: {_session.Device!.Split(" (")[0]}" : "Dockhand works without a dock, and uses it once you plug it in",
            _layoutPage is not null ? $"Starter layout: {StarterLayout.All.First(l => l.Id == _appliedLayout).Name}" : "Your own layout, as it was",
        };
        if (_placed is not null)
            done.Add($"Your first key: {_placed}");
        if ((_session.Document.Profile.Popup ?? new PopupSettings()).Hotkey is { Length: > 0 } hotkey)
            done.Add($"On-screen deck: {hotkey}, or the tray icon");
        if (_padPage is not null)
            done.Add(_padChord is null ? $"Extra pad: {_padSide} × {_padSide}. Its keys still need their shortcuts: use Learn on its page"
                : $"Extra pad: {_padSide} × {_padSide}, first key learned");
        var list = List([.. done]);
        list.Children.Add(new Border { Height = 8 });
        list.Children.Add(Note("The ? at the top right opens this again."));
        return Page("You're all set", "Here is what is ready.", list);
    }

    // ---- parts ----

    private static Control Page(string title, string text, Control content)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        var sub = new TextBlock { Text = text, Foreground = Ui.Dim, FontSize = 14.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 20) };
        Grid.SetRow(sub, 1);
        Grid.SetRow(content, 2);
        grid.Children.Add(Heading(title));
        grid.Children.Add(sub);
        grid.Children.Add(content);
        return grid;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 25, FontWeight = FontWeight.Bold, FontFamily = Ui.DisplayFont, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Strong(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold };

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = Ui.Dim, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Message() => new() { Name = "WizardMessage", FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MinHeight = 36 };

    private void Say(string text, IBrush color)
    {
        if (_message is { } message)
            (message.Text, message.Foreground) = (text, color);
    }

    private void SayPad(string text)
    {
        if (_padMessage is { } message)
            (message.Text, message.Foreground) = (text, Ui.Amber);
    }

    private static StackPanel List(params string[] lines)
    {
        var list = new StackPanel { Spacing = 12 };
        foreach (var line in lines)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*") };
            var text = new TextBlock { Text = line, FontSize = 14.5, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            row.Children.Add(new TextBlock { Text = "✓", Foreground = Ui.Ok, FontWeight = FontWeight.Bold, FontSize = 14.5 });
            row.Children.Add(text);
            list.Children.Add(row);
        }
        return list;
    }

    private static Control Two(Control left, Control right) => SideBySide([left, right], 28);

    private static Grid SideBySide(IReadOnlyList<Control> parts, double gap = 12)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(',', parts.Select(_ => "*"))), ColumnSpacing = gap, Margin = new Thickness(0, 0, 3, 0) }; // rounding would cut the last border off
        for (var i = 0; i < parts.Count; i++)
        {
            Grid.SetColumn(parts[i], i);
            grid.Children.Add(parts[i]);
        }
        return grid;
    }

    private static Control Pill(string text, IBrush color, string background) => new Border
    {
        Background = Brush.Parse(background), CornerRadius = new CornerRadius(99), Padding = new Thickness(12, 6), HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock { Text = "●  " + text, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = color },
    };

    private static Button Action(string text, string name, Func<Task> run)
    {
        var button = Ui.Button(text, "ghost");
        button.Name = name;
        button.Background = Ui.Raised;
        button.Padding = new Thickness(16, 9);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            await run();
            button.IsEnabled = true;
        };
        return button;
    }

    private Button Card(string id, string title, string text, Control? picture, bool selected, Action choose)
    {
        var content = new StackPanel { Spacing = 5 };
        if (picture is not null)
        {
            picture.Margin = new Thickness(0, 0, 0, 7);
            content.Children.Add(picture);
        }
        content.Children.Add(Strong(title));
        content.Children.Add(Note(text));
        var card = Ui.Button("", "ghost");
        card.Name = "WizardCard_" + id;
        card.Content = content;
        card.Padding = new Thickness(13);
        card.CornerRadius = new CornerRadius(14);
        card.BorderThickness = new Thickness(2);
        card.BorderBrush = selected ? Ui.Amber : Ui.Line;
        card.Background = selected ? Ui.AmberSoft : Ui.Raised;
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalAlignment = VerticalAlignment.Top;
        card.Classes.Set("active", selected);
        AutomationProperties.SetName(card, selected ? $"{title}, chosen" : title);
        card.Click += (_, _) =>
        {
            choose();
            Show();
            Focus(_next);
        };
        return card;
    }

    /// <summary>A tile that is dragged onto the glowing key. A click, or Enter, puts it there as well.</summary>
    private Button Tile(string icon, string name, Action place)
    {
        var tile = Ui.Button("", "ghost", "Drag it onto the glowing key");
        tile.Width = 78;
        tile.Padding = new Thickness(4, 10);
        tile.Background = Ui.Raised;
        tile.HorizontalContentAlignment = HorizontalAlignment.Center;
        tile.Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(tile, name);
        tile.Content = new StackPanel
        {
            Spacing = 7, IsHitTestVisible = false,
            Children = { FormPanel.IconView(icon, 24) ?? new Border { Height = 24 }, new TextBlock { Text = name, FontSize = 11.5, Foreground = Ui.Text, HorizontalAlignment = HorizontalAlignment.Center } },
        };
        Point? from = null;
        tile.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _dragged = false;
            from = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? e.GetPosition(this) : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        tile.AddHandler(PointerMovedEvent, (_, e) =>
        {
            var at = e.GetPosition(this);
            if (from is not { } start || (!_dragged && Math.Abs(at.X - start.X) + Math.Abs(at.Y - start.Y) < 8))
                return;
            _dragged = true;
            var ghost = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Background = Ui.Amber, Opacity = 0.9, Child = FormPanel.IconView(icon, 26) };
            Canvas.SetLeft(ghost, at.X - 26);
            Canvas.SetTop(ghost, at.Y - 26);
            _dragLayer.Children.Clear();
            _dragLayer.Children.Add(ghost);
            Glow(IsOverTarget(at));
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        tile.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var dropped = _dragged && IsOverTarget(e.GetPosition(this));
            EndDrag();
            if (dropped)
                Dispatcher.UIThread.Post(place); // afterwards: it rebuilds the page this event still runs in
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        tile.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        tile.Click += (_, _) =>
        {
            if (!_dragged)
                place();
        };
        return tile;

        void EndDrag()
        {
            from = null;
            _dragLayer.Children.Clear();
            Glow(false);
            Dispatcher.UIThread.Post(() => _dragged = false); // after the click that may follow right now
        }
    }

    private bool IsOverTarget(Point at) =>
        _target is { } target && target.TranslatePoint(default, this) is { } start && target.TranslatePoint(new Point(target.Bounds.Width, target.Bounds.Height), this) is { } end
            && new Rect(start, end).Contains(at);

    private void Glow(bool over)
    {
        if (_target is Border target)
            target.BorderBrush = over ? Ui.Ok : Ui.Amber;
    }

    /// <summary>What a key of the page in view shows; null for an empty one.</summary>
    private byte[]? OwnImage(int key) => _session.IsUsed(DeckControl.Key(key)) || _session.GroupCell(key) is not null ? _session.KeyImage(key) : null;

    private Control Deck(int? target = null) => new Viewbox { Child = DeckOf(OwnImage, target), StretchDirection = StretchDirection.DownOnly };

    /// <summary>A small picture of the dock with these key images; <paramref name="target"/> is the key to drop on.</summary>
    private Control DeckOf(Func<int, byte[]?> image, int? target = null)
    {
        var keys = new UniformGrid { Columns = 3, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < _session.Keys; i++)
        {
            Control face = image(i) is { } png
                ? new Image { Source = new Bitmap(new MemoryStream(png)), Stretch = Stretch.UniformToFill }
                : new TextBlock { Text = "+", FontSize = 20, Foreground = Brush.Parse("#4B5A72"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var key = new Border
            {
                Width = 66, Height = 66, Margin = new Thickness(3), Padding = new Thickness(2), CornerRadius = new CornerRadius(12), Background = Ui.Bezel, BorderThickness = new Thickness(2.5),
                BorderBrush = i == target ? _placed is null ? Ui.Amber : Ui.Ok : Brushes.Transparent,
                BoxShadow = i == target && _placed is null ? BoxShadows.Parse("0 0 14 2 #90F59E0B") : default,
                Child = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = face },
            };
            if (i == target)
                _target = key;
            keys.Children.Add(key);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { keys, Knobs() } };
        return Body(row);

        static Control Knobs() => new StackPanel
        {
            Spacing = 12, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Knob(62),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Children = { Knob(30), Knob(30) } },
            },
        };

        static Control Knob(double size) => new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brush.Parse("#222938"), BorderBrush = Brush.Parse("#2A3345"), BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Border { Width = 3, Height = size / 5, CornerRadius = new CornerRadius(1.5), Background = Brush.Parse("#5B6579"), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) },
        };
    }

    private static Border Body(Control content) => new()
    {
        Background = Ui.DeckBody, BorderBrush = Brush.Parse("#262E40"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Padding = new Thickness(14), Child = content,
    };

    private static Control KeyCap(string text) => new Border
    {
        Background = Ui.Surface, BorderBrush = Brush.Parse("#2A3346"), BorderThickness = new Thickness(1, 1, 1, 3), CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 3),
        Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold },
    };

    private static Control TrayPicture()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(new TextBlock { Text = "^", Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center });
        if (typeof(Wizard).Assembly.GetManifestResourceStream("dockhand.png") is { } icon)
            row.Children.Add(new Border { Padding = new Thickness(4), CornerRadius = new CornerRadius(6), Background = Ui.AmberSoft, Child = new Image { Source = new Bitmap(icon), Width = 20, Height = 20 } });
        row.Children.Add(new TextBlock { Text = "14:32", Foreground = Ui.Dim, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        return new Border { Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Child = row, Margin = new Thickness(0, 6, 0, 0) };
    }
}
