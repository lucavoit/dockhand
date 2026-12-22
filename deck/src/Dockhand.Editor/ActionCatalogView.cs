using System.Text.Json;
using System.Text.Json.Nodes;
using Dockhand.Actions;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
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

    public ActionCatalogView(Action<IServiceCollection>? extra = null, ISecretStore? secrets = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(secrets ?? new MemorySecretStore());
        services.AddBuiltInActions();
        extra?.Invoke(services);
        _provider = services.BuildServiceProvider();
        Registry = new ActionRegistry(_provider.GetServices<DeckActionRegistration>());
        KnobMenus = [.. _provider.GetServices<KnobMenuRegistration>()];
    }

    public ActionRegistry Registry { get; }

    /// <summary>What a knob can open on the screen when pressed.</summary>
    public IReadOnlyList<KnobMenuRegistration> KnobMenus { get; }

    public IEnumerable<DeckActionRegistration> For(Control control) =>
        Registry.All.Where(r => r.Placement switch
        {
            ActionPlacement.Knob => control.Type == ControlType.Knob,
            ActionPlacement.Screen => control.HasDisplay,
            _ => true,
        });

    public IReadOnlyList<SettingField> StyleFields { get; } = SettingsSchema.ForSettings(typeof(KeyStyle));

    public IReadOnlyList<SettingField> ScreenFields { get; } = SettingsSchema.ForSettings(typeof(Dockhand.Core.Configuration.ScreenSettings));

    public IReadOnlyList<SettingField> Fields(string actionId) =>
        Registry.Find(actionId) is { } type ? SettingsSchema.For(type) : [];

    /// <summary>The source of a dropdown's choices, or null if the field has none.</summary>
    public ISettingOptions? Options(SettingField field) =>
        field.OptionsSource is { } source ? (ISettingOptions?)_provider.GetService(source) : null;

    /// <summary>What a knob's popup can be limited to, or null if it can't.</summary>
    public ISettingOptions? Options(KnobMenuRegistration menu) =>
        menu.Options is { } source ? (ISettingOptions?)_provider.GetService(source) : null;

    /// <summary>A 144×144 PNG of the slot as the deck would show it before live data arrives.</summary>
    public byte[] Preview(Slot? slot, KeyStyle? deckStyle = null)
    {
        var style = KeyStyle.Merge(deckStyle, slot?.Style);
        if (slot is null)
            return KeyRenderer.RenderPreviewPng(c => c.Clear(SkiaSharp.SKColors.Black));
        try
        {
            var type = Registry.Find(slot.Action) ?? throw new InvalidOperationException($"Unknown action '{slot.Action}'");
            var action = (DeckAction)ActivatorUtilities.CreateInstance(_provider, type);
            action.Title = slot.Title;
            action.BindSettings(slot.Settings);
            var needsServices = Dependencies.ServiceTypes(type).Count > 0;
            return KeyRenderer.RenderPreviewPng(c =>
            {
                if (needsServices)
                    action.RenderPlaceholder(c);
                else
                    action.Render(c);
            }, style: style);
        }
        catch (Exception ex)
        {
            var message = ex.GetBaseException().Message;
            return KeyRenderer.RenderPreviewPng(c =>
            {
                c.Surface(Theme.Error);
                c.Text("ERROR", KeyCanvas.Center, 50, 26, Theme.Error, FontWeight.Bold);
                c.TextBlock(message, 80, 15, Theme.Text, 3, 17);
            }, style: style);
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
