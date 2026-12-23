using Avalonia.Input;

namespace Dockhand.Editor;

/// <summary>Turns a key press into the shortcut text Dockhand reads back, e.g. <c>Ctrl+Alt+Shift+F12</c>.</summary>
internal static class ChordCapture
{
    /// <summary>The shortcut for a key with the modifiers held, or null for a lone modifier or an unsupported key.</summary>
    public static string? Format(Key key, KeyModifiers modifiers)
    {
        var name = KeyName(key);
        if (name is null)
            return null;
        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control))
            parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt))
            parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift))
            parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta))
            parts.Add("Win");
        parts.Add(name);
        return string.Join("+", parts);
    }

    private static string? KeyName(Key key)
    {
        if (key >= Key.A && key <= Key.Z)
            return key.ToString();
        if (key >= Key.D0 && key <= Key.D9)
            return ((int)key - (int)Key.D0).ToString();
        if (key >= Key.F1 && key <= Key.F24)
            return "F" + ((int)key - (int)Key.F1 + 1);
        return key switch
        {
            Key.Enter => "Enter", Key.Tab => "Tab", Key.Space => "Space", Key.Back => "Backspace", Key.Delete => "Delete",
            Key.Insert => "Insert", Key.Home => "Home", Key.End => "End", Key.PageUp => "PageUp", Key.PageDown => "PageDown",
            Key.Left => "Left", Key.Right => "Right", Key.Up => "Up", Key.Down => "Down", Key.PrintScreen => "PrintScreen",
            Key.VolumeUp => "VolumeUp", Key.VolumeDown => "VolumeDown", Key.VolumeMute => "VolumeMute",
            Key.MediaNextTrack => "MediaNext", Key.MediaPreviousTrack => "MediaPrevious", Key.MediaPlayPause => "MediaPlayPause", Key.MediaStop => "MediaStop",
            _ => null,
        };
    }
}
