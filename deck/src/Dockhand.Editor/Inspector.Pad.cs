using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Dockhand.Core.Configuration;
using Dockhand.Device;
using DeckControl = Dockhand.Device.Control;

namespace Dockhand.Editor;

/// <summary>The shortcuts a pad sends for the selected key or knob.</summary>
internal sealed partial class Inspector
{
    private string? _learning;

    private void BuildPadShortcuts(DeckControl control)
    {
        var slot = _session.SlotOf(control);
        var card = Section("Shortcut from the pad",
            "Press Learn, then press the key on the pad. Only shortcuts the pad sends on its own work, such as Ctrl+Alt+Shift+F12 or F13 to F24.");
        card.Children.Add(ShortcutRow(control, InputBinding.Press, control.Type == ControlType.Knob ? "Press" : "Key", slot?.Chord));
        if (control.Type == ControlType.Knob)
        {
            card.Children.Add(ShortcutRow(control, InputBinding.TurnLeft, "Turn left", slot?.TurnLeft));
            card.Children.Add(ShortcutRow(control, InputBinding.TurnRight, "Turn right", slot?.TurnRight));
        }
    }

    private Avalonia.Controls.Control ShortcutRow(DeckControl control, string kind, string label, string? chord)
    {
        var box = new TextBox { Text = chord ?? "", PlaceholderText = "none yet", IsReadOnly = true, Name = "Chord_" + kind, MinWidth = 150 };
        var learning = _learning == kind;
        var learn = Ui.Button(learning ? "Press the key…" : "Learn", learning ? "primary" : "ghost", "Then press the key on the pad");
        learn.Name = "Learn_" + kind;
        var clear = Ui.Button("✕", "ghost", "Remove the shortcut");
        clear.Name = "Clear_" + kind;
        clear.IsEnabled = chord is not null;
        learn.Click += (_, _) =>
        {
            _learning = _learning == kind ? null : kind;
            Rebuild();
            if (_learning is not null)
                FocusLearning();
        };
        clear.Click += (_, _) =>
        {
            _learning = null;
            _session.SetChord(control, kind, null);
            Rebuild();
        };
        if (learning)
        {
            box.AddHandler(InputElement.KeyDownEvent, (object? _, KeyEventArgs e) =>
            {
                e.Handled = true;
                if (ChordCapture.Format(e.Key, e.KeyModifiers) is not { } text)
                    return;
                _learning = null;
                _session.SetChord(control, kind, text);
                Rebuild();
            }, RoutingStrategies.Tunnel);
            box.LostFocus += (_, _) =>
            {
                if (_learning == kind)
                {
                    _learning = null;
                    Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
                }
            };
            _learnBox = box;
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("78,*,Auto,Auto"), ColumnSpacing = 6 };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Dim });
        Grid.SetColumn(box, 1);
        Grid.SetColumn(learn, 2);
        Grid.SetColumn(clear, 3);
        row.Children.Add(box);
        row.Children.Add(learn);
        row.Children.Add(clear);
        return row;
    }

    private TextBox? _learnBox;

    private void FocusLearning() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _learnBox?.Focus());
}
