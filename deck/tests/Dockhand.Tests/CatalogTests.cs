using Dockhand.Actions;
using Dockhand.Actions.AiUsage;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Microsoft.Extensions.DependencyInjection;

namespace Dockhand.Tests;

public class CatalogTests
{
    private static ActionRegistry Registry()
    {
        var services = new ServiceCollection();
        services.AddBuiltInActions();
        return new ActionRegistry(services.BuildServiceProvider().GetServices<DeckActionRegistration>());
    }

    [Fact]
    public void Every_built_in_action_has_a_name_group_and_readable_settings()
    {
        var registry = Registry();
        Assert.NotEmpty(registry.All);
        foreach (var r in registry.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Name), r.Id);
            Assert.False(string.IsNullOrWhiteSpace(r.Group), r.Id);
            _ = SettingsSchema.For(r.ActionType); // must not throw
        }
        Assert.Equal(ActionPlacement.Knob, registry.Get("media.volume")!.Placement);
    }

    [Fact]
    public void Settings_schema_reads_kinds_choices_and_defaults()
    {
        var fields = SettingsSchema.For(typeof(AiUsageAction)).ToDictionary(f => f.Key);
        Assert.Equal(SettingKind.Choice, fields["style"].Kind);
        Assert.Contains("ring", fields["style"].Choices);
        Assert.Equal("bar", fields["style"].Default?.GetString());
        Assert.Equal(SettingKind.Number, fields["claudeLimit"].Kind);
        Assert.Equal("Claude limit", fields["claudeLimit"].Label);

        var hotkey = SettingsSchema.For(typeof(HotkeyAction));
        Assert.Equal("label", hotkey[0].Key); // base class fields first
        Assert.Equal(SettingKind.Color, hotkey.Single(f => f.Key == "color").Kind);
        Assert.Equal(SettingKind.List, hotkey.Single(f => f.Key == "keys").Kind);
        Assert.Equal(SettingKind.Integer, hotkey.Single(f => f.Key == "delayMs").Kind);
    }
}
