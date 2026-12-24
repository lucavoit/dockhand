using System.Text.Json;
using System.Text.Json.Nodes;
using Dockhand.Actions;
using Dockhand.Actions.Popups;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using Dockhand.Core.Security;
using Dockhand.Core.Services;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dockhand.Editor;

/// <summary>
/// The built-in actions as the editor needs them: names, settings fields, and offline previews
/// drawn from settings alone (services are created but never started, so nothing is fetched).
/// </summary>
public sealed class ActionCatalogView : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly ProfilePages _pages = new();

    /// <summary>Where previews find the pages' icons and colors.</summary>
    public void UseProfile(Func<Profile> profile) => _pages.Profile = profile;

    /// <summary>The pages of the profile being edited; nothing here switches the deck.</summary>
    private sealed class ProfilePages : IDeckPages
    {
        public Func<Profile> Profile { get; set; } = () => new Profile();
        public IReadOnlyList<string> Pages => [.. Profile().Pages.Where(p => p.Value.Pad is null).Select(p => p.Key)];
        public string CurrentPage => Profile().FirstPage;
        public Page? FindPage(string name) => Profile().Pages.GetValueOrDefault(name) is { Pad: null } page ? page : null;
        public void GoToPage(string page) { }
    }

    /// <summary>Live readings for previews of key groups; null if the host has none.</summary>
    public Dockhand.Core.Configuration.IGroupData? GroupData => _provider.GetService<Dockhand.Core.Configuration.IGroupData>();

    public ActionCatalogView(Action<IServiceCollection>? extra = null, ISecretStore? secrets = null, string? connectDirectory = null, Dockhand.Core.Configuration.DeckPaths? paths = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(secrets ?? new MemorySecretStore());
        services.AddSingleton(paths ?? new Dockhand.Core.Configuration.DeckPaths());
        services.AddBuiltInActions();
        if (connectDirectory is not null)
            services.AddSingleton<Dockhand.Core.Connect.IExternalActionSource>(new Dockhand.Core.Connect.FileExternalActions(connectDirectory));
        services.AddSingleton<ActionRegistry>();
        services.AddSingleton<IDeckPages>(_pages);
        extra?.Invoke(services);
        _provider = services.BuildServiceProvider();
        Registry = _provider.GetRequiredService<ActionRegistry>();
        MenuKinds = [.. _provider.GetServices<PopupMenuRegistration>()];
    }

    public ActionRegistry Registry { get; }

    /// <summary>The kinds of menus a press can open on the screen.</summary>
    public IReadOnlyList<PopupMenuRegistration> MenuKinds { get; }

    public IEnumerable<DeckActionRegistration> For(Control control) =>
        Registry.All.Where(r => r.Placement switch
        {
            ActionPlacement.Knob => control.Type == ControlType.Knob,
            ActionPlacement.Screen => control.HasDisplay,
            _ => true,
        });

    /// <summary>
    /// Actions that work as a menu entry: those a press is enough for. A toggle and a timer have to
    /// stay on a key, because they remember their state there.
    /// </summary>
    public IEnumerable<DeckActionRegistration> ForMenus =>
        Registry.All.Where(r => r.Placement == ActionPlacement.Press && r.Id is not ("deck.toggle" or "info.timer"));

    /// <summary>The icon and colour of keys that only open a menu.</summary>
    public IReadOnlyList<SettingField> MenuFields { get; } = [.. SettingsSchema.ForSettings(typeof(DeckMenu)).Where(f => f.Kind is SettingKind.Icon or SettingKind.Color)];

    /// <summary>A menu's style: as a key's, but its icons have a fixed size.</summary>
    public IReadOnlyList<SettingField> MenuStyleFields { get; } = [.. SettingsSchema.ForSettings(typeof(KeyStyle)).Where(f => f.Key != "iconSize")
        .Select(f => f.Key switch
        {
            "textSize" => f with { Label = "Size", Description = "The size of the whole menu in percent. 100 is normal." },
            "background" => f with { Description = "The background of the menu." },
            _ => f,
        })];

    /// <summary>The icon and color of a page.</summary>
    public IReadOnlyList<SettingField> PageFields { get; } = [.. SettingsSchema.ForSettings(typeof(Page)).Where(f => f.Kind is SettingKind.Icon or SettingKind.Color)];

    /// <summary>A menu entry's name, colour and icon, and the name of its action.</summary>
    public (ActionFace Face, string Kind) FaceOf(Slot entry) => OwnMenu.FaceOf(entry, Registry, _provider);

    /// <summary>A double or long press as it shows when it runs, and the name of its action.</summary>
    public (ActionFace Face, string Kind) FaceOf(ExtraPress press, Profile? profile) => ActionFaces.Of(press, profile, Registry, _provider);

    /// <summary>The name, color and icon a double or long press can have of its own.</summary>
    public IReadOnlyList<SettingField> ExtraFields { get; } = [.. SettingsSchema.ForSettings(typeof(ExtraPress)).Where(f => f.IsLook)
        .Select(f => f.Key == "label" ? f with { Label = "Name" } : f)];

    private readonly Dictionary<string, string?> _ownExtras = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What an action does by itself on a double and a long press, e.g. "Reset"; null for most.</summary>
    public string? OwnExtraPress(string actionId)
    {
        if (_ownExtras.TryGetValue(actionId, out var known))
            return known;
        if (Registry.Find(actionId) is not { } type)
            return null;
        return _ownExtras[actionId] = type.GetProperty(nameof(DeckAction.OwnExtraPress))?.DeclaringType == typeof(DeckAction)
            ? null : ((DeckAction)ActivatorUtilities.CreateInstance(_provider, type)).OwnExtraPress;
    }

    /// <summary>A small PNG of a menu entry's icon.</summary>
    public byte[] EntryIcon(ActionFace face) => KeyRenderer.RenderPreviewPng(c =>
    {
        c.Canvas.Clear(SkiaSharp.SKColors.Transparent);
        if (face.Icon is { } icon)
            icon(c, KeyCanvas.Center, KeyCanvas.Center, 130);
        else
            c.Circle(KeyCanvas.Center, KeyCanvas.Center, 40, face.Color);
    });

    internal OwnMenu Create(string name, DeckMenu menu)
    {
        var popup = ActivatorUtilities.CreateInstance<OwnMenu>(_provider);
        popup.Bind(name, menu);
        return popup;
    }

    /// <summary>A PNG of a menu as it opens on the screen, at twice its size, or null for menus that need live data.</summary>
    public byte[]? Preview(string name, DeckMenu menu, KeyStyle? behind = null)
    {
        if (menu.Show != DeckMenu.Own || menu.Entries is not { Count: > 0 })
            return null;
        var popup = Create(name, menu);
        var picture = new PopupPicture(popup.Size, popup.Round, 1, menu.Seconds > 0 ? 0.7f : 0, false, popup.Draw,
            KeyStyle.Merge(behind, menu.Style), MenuKinds.First(k => k.Id == DeckMenu.Own).AccentOf(menu));
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo((int)picture.Size.Width * 2, (int)picture.Size.Height * 2));
        picture.Paint(surface.Canvas, 2);
        using var image = surface.Snapshot();
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public IReadOnlyList<SettingField> StyleFields { get; } = SettingsSchema.ForSettings(typeof(KeyStyle));

    public IReadOnlyList<SettingField> ScreenFields { get; } = SettingsSchema.ForSettings(typeof(Dockhand.Core.Configuration.ScreenSettings));

    public IReadOnlyList<SettingField> Fields(string actionId) =>
        Registry.Get(actionId) is { Fields: { } fields } ? fields
        : Registry.Find(actionId) is { } type ? SettingsSchema.For(type) : [];

    /// <summary>The source of a dropdown's choices, or null if the field has none.</summary>
    public ISettingOptions? Options(SettingField field) =>
        field.OptionsSource is { } source ? (ISettingOptions?)_provider.GetService(source) : null;

    /// <summary>The named workflows in ShareNot's settings.</summary>
    public IReadOnlyList<string> ShareNotWorkflows => _provider.GetService<Dockhand.Actions.ShareNot.ShareNotClient>()?.Workflows() ?? [];

    /// <summary>Connected apps and what they offer, from their saved files.</summary>
    public IReadOnlyList<Dockhand.Core.Connect.ConnectAppFile> ConnectedApps =>
        _provider.GetService<Dockhand.Core.Connect.IExternalActionSource>()?.Apps ?? [];

    /// <summary>The lists connected apps serve, as <c>app/list</c> with a name to show.</summary>
    public IEnumerable<(string Source, string Name)> AppLists =>
        ConnectedApps.SelectMany(a => a.Lists.Select(l => ($"{a.Id}/{l.Key}", $"{a.Name}: {l.Key} ({l.Value.Count})")));

    /// <summary>The entries a ready-made menu always has, or null if it has none to arrange.</summary>
    public IReadOnlyList<MenuEntry>? Entries(PopupMenuRegistration menu, Profile profile) =>
        menu.Entries is { } type ? ((IMenuEntries)ActivatorUtilities.CreateInstance(_provider, type)).All(profile) : null;

    /// <summary>What a menu can be limited to, or null if it can't.</summary>
    public ISettingOptions? Options(PopupMenuRegistration menu) =>
        menu.Options is { } source ? (ISettingOptions?)_provider.GetService(source) : null;

    private static readonly Dictionary<string, string> KnobIcons = new()
    {
        ["media.volume"] = "volume-2", ["deck.brightness"] = "sun", ["knob.keys"] = "keyboard", ["toggl.knob"] = "list-video",
    };

    /// <summary>A 144×144 PNG of the slot as the deck would show it before live data arrives.</summary>
    public byte[] Preview(Slot? slot, KeyStyle? deckStyle = null, Profile? profile = null, int place = 0, int keys = 6)
    {
        if (slot is null)
            return Themes.ForKey(deckStyle, null, place, keys)?.Scene is { } scene ? KeyRenderer.RenderPreviewPng(new SceneFace(scene, null), scene.Scene.Still)
                : KeyRenderer.RenderPreviewPng(c => c.Clear(SkiaSharp.SKColors.Black));
        return Draw(slot, deckStyle, profile, place, keys, static (draw, style) => KeyRenderer.RenderPreviewPng(draw, style: style));
    }

    /// <summary>The same key, ready to be drawn at any moment of the scene behind it. Null if it has none.</summary>
    internal SceneFace? OnScene(Slot? slot, KeyStyle? deckStyle, Profile? profile, int place, int keys)
    {
        if (slot is null)
            return Themes.ForKey(deckStyle, null, place, keys)?.Scene is { } scene ? new SceneFace(scene, null) : null;
        return Draw(slot, deckStyle, profile, place, keys, static (draw, style) =>
        {
            if (style?.Scene is not { } scene)
                return null;
            var content = KeyRenderer.Record(draw, style, out var drawn);
            return SceneFace.Of(scene, content, drawn);
        });
    }

    /// <summary>Finds out what a key shows and in which style, and hands both on.</summary>
    private T Draw<T>(Slot slot, KeyStyle? deckStyle, Profile? profile, int place, int keys, Func<Action<KeyCanvas>, KeyStyle?, T> make)
    {
        var style = Themes.ForKey(deckStyle, slot, place, keys);
        void Marks(KeyCanvas c)
        {
            if (PressMarks.Shows(slot, profile?.Presses))
                PressMarks.Draw(c, slot);
        }
        try
        {
            var shown = Registry.DisplayOf(slot); // a picture of its own: the preset of the action or the key's choice
            if (slot is { Action.Length: 0, Menu: { } name } && shown is null)
            {
                var menu = profile?.FindMenu(name);
                var key = new MenuKeyAction(name, menu, MenuKinds.FirstOrDefault(k => k.Id == menu?.Show)) { Title = slot.Title };
                return make(c => { key.Render(c); MenuKeyAction.DrawSign(c); Marks(c); }, style);
            }
            if (slot.Action.Length == 0 && shown is null) // only a double or long press
                return make(c => { c.Surface(); Marks(c); }, style);
            var (shownId, shownSettings) = shown is null ? (slot.Action, slot.Settings) : (shown.Action, shown.Settings);
            if (Registry.Find(shownId) is null && Dockhand.Core.Connect.ConnectCatalog.Split(shownId) is not null)
                return make(c => Dockhand.Core.Connect.ConnectCatalog.DrawRemoved(c, slot.Title), style);
            // Knobs have no screen, so their actions draw nothing of their own.
            if (Registry.Get(shownId) is { Placement: ActionPlacement.Knob, AppId: null })
                return make(c =>
                {
                    c.Surface();
                    c.Icon(KnobIcons.GetValueOrDefault(shownId, "rotate-cw"), KeyCanvas.Center, KeyCanvas.Center, 72, Theme.Accent);
                }, style);
            var type = Registry.Find(shownId) ?? throw new InvalidOperationException($"Unknown action '{shownId}'");
            var action = (DeckAction)ActivatorUtilities.CreateInstance(_provider, type);
            action.Title = slot.Title;
            action.BindSettings(shownSettings);
            if (action is Dockhand.Core.Connect.ExternalAction external)
                external.Bind(shownId, Registry.Get(shownId));
            if (profile?.Visuals?.LiveStates != false && LiveStateAttribute.Of(type) is { Count: > 0 } states)
                style = KeyStyle.Merge(style, new KeyStyle { Live = new LiveKey(states, slot.Live) });
            var needsServices = Dependencies.ServiceTypes(type).Count > 0;
            return make(c =>
            {
                if (needsServices)
                    action.RenderPlaceholder(c);
                else
                    action.Render(c);
                if (slot.Menu is not null)
                    MenuKeyAction.DrawSign(c);
                Marks(c);
            }, style);
        }
        catch (Exception ex)
        {
            var message = ex.GetBaseException().Message;
            return make(c =>
            {
                c.Surface(Theme.Error);
                c.Text("ERROR", KeyCanvas.Center, 50, 26, Theme.Error, FontWeight.Bold);
                c.TextBlock(message, 80, 15, Theme.Text, 3, 17);
            }, style);
        }
    }

    public void Dispose() => _provider.Dispose();
}

/// <summary>Edits one slot's settings object, dropping values that equal the default so profile.json stays short.</summary>
public sealed class SettingsEditor(IReadOnlyList<SettingField> fields, JsonElement? settings)
{
    private readonly JsonObject _values = settings is { ValueKind: JsonValueKind.Object } s
        ? JsonNode.Parse(s.GetRawText())!.AsObject()
        : [];

    public IReadOnlyList<SettingField> Fields { get; } = fields;

    public JsonNode? Get(string key) => _values[key];

    public string GetText(SettingField field)
    {
        var node = _values[field.Key] ?? (field.Default is { } d ? JsonNode.Parse(d.GetRawText()) : null);
        return node switch
        {
            null => "",
            JsonValue v when v.TryGetValue<string>(out var str) => str,
            JsonArray a when field.Kind == SettingKind.List => string.Join(Environment.NewLine, a.Select(x => x?.ToString() ?? "")),
            _ => node.ToJsonString(new JsonSerializerOptions { WriteIndented = field.Kind == SettingKind.Json }),
        };
    }

    public bool GetBool(SettingField field) =>
        (_values[field.Key] ?? (field.Default is { } d ? JsonNode.Parse(d.GetRawText()) : null)) is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Sets a field from the text in its editor. Returns an error message for invalid input.</summary>
    public string? SetText(SettingField field, string? text)
    {
        text ??= "";
        JsonNode? node;
        switch (field.Kind)
        {
            case SettingKind.Integer:
                if (text.Trim().Length == 0) { node = null; break; }
                if (!long.TryParse(text.Trim(), out var l)) return "Enter a whole number.";
                node = JsonValue.Create(l);
                break;
            case SettingKind.Number:
                if (text.Trim().Length == 0) { node = null; break; }
                if (!double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dbl)
                    && !double.TryParse(text.Trim(), out dbl)) return "Enter a number.";
                node = JsonValue.Create(dbl);
                break;
            case SettingKind.List:
                var items = text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                node = items.Length == 0 ? null : new JsonArray([.. items.Select(x => (JsonNode)JsonValue.Create(x)!)]);
                break;
            case SettingKind.Json:
                if (text.Trim().Length == 0) { node = null; break; }
                try { node = JsonNode.Parse(text); }
                catch (JsonException ex) { return "Invalid JSON: " + ex.Message; }
                break;
            case SettingKind.Color:
                if (text.Trim().Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), "^#[0-9a-fA-F]{6}$")) return "Use #rrggbb.";
                node = text.Trim().Length == 0 ? null : JsonValue.Create(text.Trim());
                break;
            default:
                node = text.Length == 0 ? null : JsonValue.Create(text);
                break;
        }
        Put(field, node);
        return null;
    }

    /// <summary>Writes what a dropdown option stands for; null (nothing picked) clears all of its settings.</summary>
    public void SetOption(ISettingOptions source, SettingOption? option)
    {
        foreach (var key in source.Keys)
        {
            if (option?.Values.GetValueOrDefault(key) is { } value)
                _values[key] = value.DeepClone();
            else
                _values.Remove(key);
        }
    }

    public void SetBool(SettingField field, bool value) => Put(field, JsonValue.Create(value));

    private void Put(SettingField field, JsonNode? node)
    {
        if (node is null || (field.Default is { } d && JsonNode.DeepEquals(node, JsonNode.Parse(d.GetRawText()))))
            _values.Remove(field.Key);
        else
            _values[field.Key] = node;
    }

    public JsonElement? ToElement() => _values.Count == 0 ? null : JsonSerializer.SerializeToElement(_values);
}
