using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>The screensaver page: always there, shows things but does nothing. Its tiles are not actions.</summary>
public sealed partial class EditorSession
{
    private SaverTile? _copiedTile;

    /// <summary>True while the window shows the screensaver instead of a page.</summary>
    public bool OnSaver { get; private set; }

    /// <summary>True while the running deck shows its screensaver.</summary>
    public bool SaverShows => _live is { Screensaver: true };

    /// <summary>The screensaver and sleep settings, with those of older profiles.</summary>
    public ScreenSettings Screen => Document.Profile.Screen ?? new ScreenSettings { SleepAfterMinutes = Document.Profile.SleepAfterMinutes };

    public void SelectSaver()
    {
        OnSaver = true;
        LeaveDeckStyle();
        _tryKeys = false;
        EditingMenu = null;
        if (!HasScreen(Selected))
            Selected = Control.Key(0);
        Changed?.Invoke();
    }

    /// <summary>Goes back to the pages, and ends the screensaver on the deck if it was shown from here.</summary>
    private void LeaveSaver()
    {
        if (!OnSaver)
            return;
        OnSaver = false;
        if (SaverShows)
            _ = ShowSaverAsync(false);
    }

    /// <summary>Shows the screensaver on the deck now, or ends it.</summary>
    public async Task ShowSaverAsync(bool show)
    {
        SaveIfDirty();
        await _client.SendAsync(new DeckRequest("screensaver", Value: show ? 1 : 0));
    }

    /// <summary>True if something is on this control: an action or menu, or a tile of the screensaver.</summary>
    public bool IsUsed(Control control) => OnSaver ? TileOf(control) is not null : SlotOf(control) is not null;

    public SaverTile? TileOf(Control control) => HasScreen(control) && control.Index < Keys ? Tiles()[control.Index] : null;

    /// <summary>Puts one of <see cref="SaverTile.Kinds"/> on a key. One that is there already keeps its settings.</summary>
    public void SetTileKind(Control control, string kind)
    {
        if (HasScreen(control) && TileOf(control)?.Show != kind)
            SetTile(control, new SaverTile { Show = kind });
    }

    /// <summary>Changes the settings of a key's tile from the inspector's form values.</summary>
    public void SetTileSettings(Control control, JsonElement? values)
    {
        if (TileOf(control) is not { } old)
            return;
        var tile = values is { ValueKind: JsonValueKind.Object } v ? v.Deserialize<SaverTile>(ProfileJson.Options)! : new SaverTile();
        tile.Show = old.Show;
        if (JsonSerializer.Serialize(tile) == JsonSerializer.Serialize(old))
            return;
        var tiles = Tiles();
        tiles[control.Index] = tile;
        SaveTiles(tiles, $"saver {control}");
    }

    private void SetTile(Control control, SaverTile? tile)
    {
        var tiles = Tiles();
        tiles[control.Index] = tile;
        SaveTiles(tiles);
    }

    private SaverTile?[] Tiles()
    {
        var columns = Keys <= 6 ? 3 : 5;
        return [.. Screen.Tiles(columns, (Keys + columns - 1) / columns)];
    }

    private void SaveTiles(SaverTile?[] tiles, string? step = null)
    {
        var screen = JsonSerializer.Deserialize<ScreenSettings>(JsonSerializer.Serialize(Screen, ProfileJson.Options), ProfileJson.Options)!;
        screen.ScreensaverClock = true; // the tiles say it from now on
        screen.Keys = [.. tiles.Reverse().SkipWhile(t => t is null).Reverse()];
        if (step is null)
            Revision++;
        Document.SetScreen(screen, step ?? $"saver{Revision}");
        Changed?.Invoke();
    }

    private static SaverTile CloneOf(SaverTile tile) => JsonSerializer.Deserialize<SaverTile>(JsonSerializer.Serialize(tile))!;

    private byte[] SaverImage(int index)
    {
        // The deck's own frames move.
        if (_live is { Screensaver: true, Frames: { } frames } && !Document.Dirty && frames.TryGetValue(index, out var png) && png is not null)
            return png;
        return DeckRuntime.ScreensaverKey(Screen, index, Keys, DateTime.Now, SaverStyle);
    }

    /// <summary>What a tile looks like in the shelf.</summary>
    internal static byte[] SaverTilePicture(string kind) => DeckRuntime.ScreensaverKey(new ScreenSettings
    {
        ScreensaverBackground = "#1b2130",
        Keys = [new SaverTile { Show = kind, Label = "Text", Icon = "type" }],
    }, 0, 1, DateTime.Now);
}
