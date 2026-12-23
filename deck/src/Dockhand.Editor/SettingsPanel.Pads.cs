using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;

namespace Dockhand.Editor;

/// <summary>The "Pads" cards of Settings > Other inputs: extra pads whose keys have actions of their own.</summary>
internal sealed partial class SettingsPanel
{
    private Dictionary<string, Pad> _pads = new(StringComparer.OrdinalIgnoreCase);
    private bool _padsLoaded;
    private (string Pad, int Key, string Which)? _listeningPad;

    private void SavePads() =>
        _session.SetPads(_pads.Count == 0 ? null : _pads.ToDictionary(p => p.Key, p => new Pad { Keys = [.. p.Value.Keys] }, StringComparer.OrdinalIgnoreCase));

    private void RebuildInputs() => Dispatcher.UIThread.Post(() => Show(SettingsTab.Inputs));

    /// <summary>Actions a pad key can run: anything a deck key can press, except pictures such as the clock.</summary>
    private List<DeckActionRegistration> PadActions() =>
        [.. _session.Catalog.Registry.All.Where(r => r.Placement != ActionPlacement.Screen && (r.CanPress || r.CanTurn))
            .OrderBy(r => r.Group, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)];

    private void BuildPads()
    {
        if (!_padsLoaded)
        {
            _pads = new Dictionary<string, Pad>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, pad) in _session.Document.Profile.Pads ?? [])
                _pads[name] = new Pad { Keys = [.. pad.Keys.Select(k => k is null ? null : Clone(k))] };
            _padsLoaded = true;
            _listeningPad = null;
        }
        var intro = Section("Pads with their own keys",
            "Instead of standing in for a key of the deck, a pad key can run its own action. Add a pad, add a key for each button on it, press Learn and hit "
            + "the button, and pick what it does. Actions that turn (volume, brightness) also get a shortcut for each turning direction.");
        var actions = PadActions();
        foreach (var name in _pads.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList())
            BuildPad(name, _pads[name], actions);
        var add = Ui.Button("Add pad", "primary", "A macro pad, keyboard or knob box with keys of its own");
        add.Name = "AddPad";
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Click += (_, _) =>
        {
            var name = "Pad 1";
            for (var i = 2; _pads.ContainsKey(name); i++)
                name = $"Pad {i}";
            _pads[name] = new Pad { Keys = [new PadKey()] };
            SavePads();
            RebuildInputs();
        };
        intro.Children.Add(add);
    }

    private static PadKey Clone(PadKey k) => new()
    {
        Action = k.Action, Title = k.Title, Settings = k.Settings, Style = k.Style, Menu = k.Menu, Chord = k.Chord, TurnLeft = k.TurnLeft, TurnRight = k.TurnRight,
    };

    private void BuildPad(string name, Pad pad, List<DeckActionRegistration> actions)
    {
        var card = Section(null);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        var title = new TextBox { Text = name, Name = "PadName_" + name, FontWeight = Avalonia.Media.FontWeight.SemiBold };
        title.LostFocus += (_, _) =>
        {
            var to = title.Text?.Trim();
            if (string.IsNullOrEmpty(to) || to == name || _pads.ContainsKey(to))
                return;
            _pads.Remove(name);
            _pads[to] = pad;
            SavePads();
            RebuildInputs();
        };
        var addKey = Ui.Button("Add key", "ghost", "One more button on this pad");
        addKey.Name = "AddKey_" + name;
        addKey.Click += (_, _) =>
        {
            pad.Keys.Add(new PadKey());
            SavePads();
            RebuildInputs();
        };
        var remove = Ui.Button("Remove pad", "ghost");
        remove.Name = "RemovePad_" + name;
        remove.Click += (_, _) =>
        {
            _pads.Remove(name);
            SavePads();
            RebuildInputs();
        };
        Grid.SetColumn(addKey, 1);
        Grid.SetColumn(remove, 2);
        head.Children.Add(title);
        head.Children.Add(addKey);
        head.Children.Add(remove);
        card.Children.Add(head);

        for (var at = 0; at < pad.Keys.Count; at++)
        {
            var index = at;
            var key = pad.Keys[at] ??= new PadKey();
            var listening = _listeningPad == (name, index, InputBinding.Press);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto,Auto"), Margin = new Thickness(0, 4, 0, 0) };
            var chord = new TextBlock
            {
                Text = listening ? "Press the key on the pad\u2026" : string.IsNullOrWhiteSpace(key.Chord) ? "No shortcut yet" : key.Chord,
                Foreground = string.IsNullOrWhiteSpace(key.Chord) || listening ? Ui.Amber : Ui.Text, VerticalAlignment = VerticalAlignment.Center,
            };
            var picker = new ComboBox
            {
                ItemsSource = actions.Select(a => a.Group is { Length: > 0 } g ? $"{g} \u00B7 {a.DisplayName}" : a.DisplayName).ToList(),
                HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 190, Margin = new Thickness(8, 0), Name = $"PadAction_{name}_{index}",
                PlaceholderText = "Pick an action",
            };
            picker.SelectedIndex = actions.FindIndex(a => string.Equals(a.Id, key.Action, StringComparison.OrdinalIgnoreCase));
            picker.SelectionChanged += (_, _) =>
            {
                if (_building || picker.SelectedIndex < 0 || actions[picker.SelectedIndex].Id == key.Action)
                    return;
                key.Action = actions[picker.SelectedIndex].Id;
                key.Settings = null;
                SavePads();
                RebuildInputs();
            };
            var learn = Ui.Button(listening ? "Cancel" : "Learn", "ghost", "Then press the key on the pad");
            learn.Name = $"PadLearn_{name}_{index}";
            learn.Click += (_, _) =>
            {
                if (listening)
                {
                    _listeningPad = null;
                }
                else
                {
                    // Windows would swallow the shortcut before this window sees it, so release it first.
                    _listeningPad = (name, index, InputBinding.Press);
                    key.Chord = null;
                    SavePads();
                }
                RebuildInputs();
            };
            var delete = Ui.Button("Remove", "ghost");
            delete.Name = $"PadRemove_{name}_{index}";
            delete.Click += (_, _) =>
            {
                pad.Keys.RemoveAt(index);
                SavePads();
                RebuildInputs();
            };
            Grid.SetColumn(picker, 1);
            Grid.SetColumn(learn, 2);
            Grid.SetColumn(delete, 3);
            foreach (var c in new Avalonia.Controls.Control[] { chord, picker, learn, delete })
                row.Children.Add(c);
            card.Children.Add(row);

            if (key.Action.Length > 0 && actions.Find(a => string.Equals(a.Id, key.Action, StringComparison.OrdinalIgnoreCase))?.CanTurn == true)
            {
                // A knob on the pad sends one shortcut per direction; each turns the action by one step.
                card.Children.Add(TurnRow(name, index, key, InputBinding.TurnLeft, "Turn left", key.TurnLeft, pad));
                card.Children.Add(TurnRow(name, index, key, InputBinding.TurnRight, "Turn right", key.TurnRight, pad));
            }
            if (key.Action.Length > 0)
            {
                var fields = _session.Catalog.Fields(key.Action).Where(f => !f.IsLook && !f.Advanced).ToList();
                var editor = new SettingsEditor(fields, key.Settings);
                foreach (var field in fields)
                    card.Children.Add(FieldEditor(editor, field, v =>
                    {
                        key.Settings = v;
                        SavePads();
                    }));
            }
        }
        if (pad.Keys.Count == 0)
            card.Children.Add(new TextBlock { Text = "No keys yet. Add one for each button on the pad.", Foreground = Ui.Dim });
    }

    private Grid TurnRow(string name, int index, PadKey key, string which, string label, string? chord, Pad pad)
    {
        var listening = _listeningPad == (name, index, which);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 0) };
        var text = new TextBlock
        {
            Text = listening ? "Press the key on the pad\u2026" : string.IsNullOrWhiteSpace(chord) ? "none" : chord,
            Foreground = listening ? Ui.Amber : string.IsNullOrWhiteSpace(chord) ? Ui.Dim : Ui.Text, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
        };
        var title = new TextBlock { Text = label, Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        var learn = Ui.Button(listening ? "Cancel" : "Learn", "ghost", "Then turn the knob that way, or press its key");
        learn.Name = $"PadLearn_{name}_{index}_{which}";
        learn.Click += (_, _) =>
        {
            if (listening)
            {
                _listeningPad = null;
            }
            else
            {
                _listeningPad = (name, index, which);
                SetTurn(key, which, null);
                SavePads();
            }
            RebuildInputs();
        };
        var clear = Ui.Button("Clear", "ghost");
        clear.Name = $"PadClear_{name}_{index}_{which}";
        clear.Click += (_, _) =>
        {
            SetTurn(key, which, null);
            SavePads();
            RebuildInputs();
        };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(learn, 2);
        Grid.SetColumn(clear, 3);
        foreach (var c in new Avalonia.Controls.Control[] { text, title, learn, clear })
            row.Children.Add(c);
        return row;
    }

    private static void SetTurn(PadKey key, string which, string? chord)
    {
        if (which == InputBinding.TurnLeft)
            key.TurnLeft = chord;
        else if (which == InputBinding.TurnRight)
            key.TurnRight = chord;
        else
            key.Chord = chord;
    }

    /// <summary>While a pad key learns, takes the next key as its shortcut. True if the key was used up.</summary>
    private bool CapturePad(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers)
    {
        if (_listeningPad is not { } at || !_pads.TryGetValue(at.Pad, out var pad) || at.Key >= pad.Keys.Count)
            return false;
        if (key == Avalonia.Input.Key.Escape)
        {
            _listeningPad = null;
            RebuildInputs();
            return true;
        }
        if (ChordCapture.Format(key, modifiers) is not { } chord)
            return true;
        SetTurn(pad.Keys[at.Key] ??= new PadKey(), at.Which, chord);
        _listeningPad = null;
        SavePads();
        RebuildInputs();
        return true;
    }
}
