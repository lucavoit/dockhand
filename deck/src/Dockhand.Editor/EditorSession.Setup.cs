using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Device;

namespace Dockhand.Editor;

/// <summary>A page to start from, offered by the getting-started wizard. The last key is empty: the wizard has you fill it.</summary>
internal sealed record StarterLayout(string Id, string Name, string Text, string Json)
{
    /// <summary>A fresh copy each time, since the profile keeps it.</summary>
    public Page Page => ProfileJson.Parse($$"""{ "pages": { "main": {{Json}} } }""").Pages["main"];

    private const string Media = """
        [ { "action": "media.key", "settings": { "key": "previous" } }, { "action": "media.key", "settings": { "key": "playPause" } }, { "action": "media.key", "settings": { "key": "next" } } ]
        """;

    public static readonly IReadOnlyList<StarterLayout> All =
    [
        new("time", "Time and media", "Toggl timer, clock, song, mute, CPU. Toggl needs your token.", $$"""
            { "keys": [ { "action": "toggl.timer" }, { "action": "info.clock" }, { "action": "media.nowPlaying", "settings": { "onlyThisApp": false } },
                        { "action": "audio.mute" }, { "action": "info.stats" } ],
              "buttons": {{Media}},
              "knobs": [ { "action": "toggl.knob" }, { "action": "media.volume" }, { "action": "deck.brightness" } ] }
            """),
        new("system", "System basics", "Mute, microphone, screenshot, CPU, Explorer.", $$"""
            { "keys": [ { "action": "audio.mute" }, { "action": "audio.mute", "settings": { "device": "microphone" } }, { "action": "system.screenshot" },
                        { "action": "info.stats" }, { "action": "system.launch", "settings": { "path": "explorer.exe", "label": "Explorer", "icon": "folder", "color": "#f59e0b" } } ],
              "buttons": {{Media}},
              "knobs": [ null, { "action": "media.volume" }, { "action": "deck.brightness" } ] }
            """),
        new("empty", "Empty", "Start from nothing and drag everything yourself.", "{}"),
    ];
}

/// <summary>What the getting-started wizard does to the profile and the running deck.</summary>
public sealed partial class EditorSession
{
    /// <summary>True from the very first start until the wizard was closed.</summary>
    public bool IsFirstRun => FirstRun.IsPending(Paths);

    public void EndFirstRun() => FirstRun.Done(Paths);

    /// <summary>
    /// Puts a starter layout in place and shows it. On the first run it takes the place of the example;
    /// later it becomes a page of its own, so nothing you made is lost. <paramref name="earlier"/> is the
    /// page an earlier choice in the same wizard made. One undo step.
    /// </summary>
    internal string ApplyStarter(StarterLayout layout, bool replaceAll, string? earlier = null)
    {
        var name = replaceAll ? "main" : layout.Name;
        Document.Edit(p =>
        {
            var pages = new Dictionary<string, Page>(StringComparer.OrdinalIgnoreCase);
            foreach (var (old, page) in p.Pages)
            {
                if (replaceAll ? page.Pad is not null : !string.Equals(old, earlier, StringComparison.OrdinalIgnoreCase))
                    pages[old] = page;
            }
            var stem = name;
            for (var i = 2; pages.ContainsKey(name); i++)
                name = $"{stem} {i}";
            pages[name] = layout.Page;
            p.Pages = pages;
            if (replaceAll)
                p.StartPage = name;
        }, mergeKey: null);
        Revision++;
        SelectPage(name);
        return name;
    }

    /// <summary>The first display key with nothing on it, or null if the page is full.</summary>
    internal int? FirstEmptyKey => Enumerable.Range(0, Keys).Where(i => !IsUsed(Control.Key(i)) && GroupCell(i) is null).Select(i => (int?)i).FirstOrDefault();

    /// <summary>Lights every key of the deck for a moment. False if there is none.</summary>
    internal async Task<bool> LightTestAsync() => (await _client.SendAsync(new DeckRequest("test")))?.Ok == true;

    /// <summary>Has the running deck look for its hardware again, and reads what it found.</summary>
    internal async Task FindDeckAsync()
    {
        await _client.SendAsync(new DeckRequest("reconnect"));
        await PollAsync();
    }
}
