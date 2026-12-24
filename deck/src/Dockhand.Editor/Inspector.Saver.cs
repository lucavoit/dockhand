using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Runtime;

namespace Dockhand.Editor;

/// <summary>The sidebar of the screensaver page: the selected key, the background, and when it shows.</summary>
internal sealed partial class Inspector
{
    private static readonly IReadOnlyList<SettingField> TileFields = SettingsSchema.ForSettings(typeof(SaverTile));

    private void BuildSaver()
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, -6, 0) };
        head.Children.Add(new TextBlock { Text = "Screensaver", FontSize = 22, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont, VerticalAlignment = VerticalAlignment.Center });
        var shows = _session.SaverShows;
        var show = Ui.Button(shows ? "Stop" : "Show it on the deck", "ghost", !_session.Live ? "Start Dockhand to try this" : shows ? "Brings the keys back" : "Any press ends it");
        show.Name = "ShowSaver";
        show.IsEnabled = _session.Live;
        show.Click += async (_, _) => await _session.ShowSaverAsync(!shows);
        Grid.SetColumn(show, 1);
        head.Children.Add(show);
        _panel.Children.Add(head);

        var control = _session.Selected;
        var tile = _session.TileOf(control);
        var (name, about) = tile is null ? ("Only the background", "Drag a tile here, or click one below, to show something on top.") : Shelf.SaverText(tile.Show);
        var card = Section(null);
        card.Children.Add(OneCard(new Border
        {
            Width = 60, Height = 60, CornerRadius = new CornerRadius(11), ClipToBounds = true, Background = Ui.Bezel,
            Child = new Image { Source = new Bitmap(new MemoryStream(DeckRuntime.ScreensaverKey(_session.Screen, control.Index, _session.Keys, DateTime.Now, _session.SaverStyle))) },
        }, $"{Heading(control)}: {char.ToLowerInvariant(name[0])}{name[1..]}", about));
        if (tile is not null)
        {
            var editor = new SettingsEditor(TileFields, JsonSerializer.SerializeToElement(tile, ProfileJson.Options));
            foreach (var field in TileFields.Where(f => SaverTile.Uses(tile.Show, f.Key)))
                card.Children.Add(FieldEditor(editor, field, v => _session.SetTileSettings(control, v)));
            var remove = Ui.Button("Remove", "ghost", "Shows only the background. Undo brings it back.");
            remove.Name = "RemoveTile";
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            remove.Margin = new Thickness(-12, 0, 0, -6);
            remove.Click += (_, _) => _session.Clear(control);
            card.Children.Add(remove);
        }

        // Both cards write the same settings, so they share one editor.
        var screen = new SettingsEditor(_session.Catalog.ScreenFields, _session.ScreenValues());
        void AddFields(StackPanel to, params string[] keys)
        {
            foreach (var key in keys)
                to.Children.Add(FieldEditor(screen, _session.Catalog.ScreenFields.First(f => f.Key == key), v => _session.SetScreen(v)));
        }
        AddFields(Section("Background of all keys"), "screensaverImage", "screensaverFit", "screensaverScale", "screensaverBackground");
        AddFields(Section("When it shows"), "screensaverWhenLocked", "screensaverAfterMinutes", "sleepAfterMinutes");
    }
}
