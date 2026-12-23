using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Device;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Dockhand.Core.Actions;

/// <summary>What happens to a press while a service the action needs is not ready yet.</summary>
public enum PressPolicy
{
    /// <summary>Hold the press until the services are ready (up to 10 s), then run it.</summary>
    Wait,

    /// <summary>Drop the press and flash an alert.</summary>
    Reject,
}

/// <summary>
/// Base class for everything you can put on a key, button or knob. Override only what you need.
/// Services the action needs are constructor parameters; the runtime injects them and shows
/// <see cref="RenderPlaceholder"/> until they are ready. Prefer <see cref="DeckAction{TSettings}"/>.
/// </summary>
public abstract class DeckAction
{
    internal IActionHost? Host { get; set; }

    /// <summary>The control this instance is bound to.</summary>
    public Control Control => Host?.Control ?? default;

    /// <summary>Optional label from the profile (<c>"title"</c>), shown by the default placeholder.</summary>
    public string? Title { get; internal set; }

    /// <summary>Pages, brightness, sleep and nested actions.</summary>
    protected IDeckController Deck => Host?.Deck ?? throw new InvalidOperationException("Action is not attached to a deck.");

    protected ILogger Log => Host?.Log ?? NullLogger.Instance;

    public virtual PressPolicy WhenNotReady => PressPolicy.Wait;

    /// <summary>True while the key plays an animation; its frames are then not written to the frame cache.</summary>
    public virtual bool IsAnimated => false;

    public virtual Task OnAppearAsync() => Task.CompletedTask;
    public virtual Task OnDisappearAsync() => Task.CompletedTask;
    public virtual Task OnKeyDownAsync() => Task.CompletedTask;
    public virtual Task OnKeyUpAsync() => Task.CompletedTask;

    /// <summary>Knob turned; <paramref name="ticks"/> is positive clockwise.</summary>
    public virtual Task OnTurnAsync(int ticks) => Task.CompletedTask;

    /// <summary>
    /// For actions that do something on a double or long press by themselves: its name, e.g. "Reset".
    /// The runtime tells the presses apart. The normal press then runs at once, so this has to undo it. A
    /// double or long press set on the key replaces it.
    /// </summary>
    public virtual string? OwnExtraPress => null;

    /// <summary>Does what <see cref="OwnExtraPress"/> names.</summary>
    public virtual Task OnOwnExtraPressAsync() => Task.CompletedTask;

    /// <summary>Draws the key once every service it needs is ready.</summary>
    public virtual void Render(KeyCanvas canvas) => RenderPlaceholder(canvas);

    /// <summary>
    /// Cheap drawing from settings alone, used before services are ready and when no cached frame
    /// exists. Must not touch services or I/O.
    /// </summary>
    public virtual void RenderPlaceholder(KeyCanvas canvas)
    {
        canvas.Surface();
        canvas.TextBlock(Title ?? GetType().Name.Replace("Action", ""), 66, 22, Theme.Text, 3, 25, FontWeight.Bold);
    }

    /// <summary>
    /// Name, colour and icon in one line of a menu, from settings alone. Null = the label from the
    /// settings or the action's name.
    /// </summary>
    public virtual ActionFace? Face => null;

    /// <summary>Asks the runtime to draw this key again (only uploaded if the image changed).</summary>
    protected void Redraw() => Host?.Redraw();

    /// <summary>Redraws on a fixed interval while the action is visible (clocks, timers).</summary>
    protected void RedrawEvery(TimeSpan interval) => Host?.RedrawEvery(interval);

    protected void ShowOk() => Host?.Flash(success: true);

    protected void ShowAlert() => Host?.Flash(success: false);

    /// <summary>Fills in what the profile says, for drawing without a deck.</summary>
    public void Setup(string? title, JsonElement? settings)
    {
        Title = title;
        BindSettings(settings);
    }

    internal virtual void BindSettings(JsonElement? settings)
    {
    }
}

/// <summary>How an action shows in a menu. <paramref name="Icon"/> draws at a centre and size.</summary>
public sealed record ActionFace(string Label, SKColor Color, Action<KeyCanvas, float, float, float>? Icon = null);

/// <summary>An action with typed settings, read from the <c>"settings"</c> object in profile.json.</summary>
public abstract class DeckAction<TSettings> : DeckAction where TSettings : class, new()
{
    public TSettings Settings { get; private set; } = new();

    internal override void BindSettings(JsonElement? settings)
    {
        Settings = settings is { ValueKind: JsonValueKind.Object } element
            ? element.Deserialize<TSettings>(ProfileJson.Options) ?? new TSettings()
            : new TSettings();
        OnSettings();
    }

    /// <summary>The settings were read; an action can fill in here what they leave open.</summary>
    protected virtual void OnSettings()
    {
    }
}

/// <summary>Shared colours so built-in keys look consistent.</summary>
public static class Theme
{
    public static readonly SKColor Background = KeyCanvas.DefaultSurface;
    public static readonly SKColor Track = KeyCanvas.Color("#262e3f");
    public static readonly SKColor Text = KeyCanvas.Color("#eef1f6");
    public static readonly SKColor Dim = KeyCanvas.Color("#8c97ab");
    /// <summary>Dockhand amber, the brand colour.</summary>
    public static readonly SKColor Accent = KeyCanvas.Color("#f59e0b");
    public static readonly SKColor Ok = KeyCanvas.Color("#34d399");
    public static readonly SKColor Warn = KeyCanvas.Color("#f59e0b");
    public static readonly SKColor Error = KeyCanvas.Color("#ef4444");
}

/// <summary>Deck-level operations available to actions.</summary>
public interface IDeckController
{
    string CurrentPage { get; }
    IReadOnlyList<string> Pages { get; }

    /// <summary>The profile's start page, or its first page.</summary>
    string HomePage { get; }
    void GoToPage(string page);
    void NextPage();
    void PreviousPage();

    /// <summary>Returns to the page shown before the last <see cref="GoToPage"/> (folders).</summary>
    void Back();

    int Brightness { get; }
    void SetBrightness(int percent);
    bool IsAsleep { get; }
    void Sleep();
    void Wake();

    /// <summary>Runs another action's press once (multi-actions). The action is created, pressed and discarded.</summary>
    Task PressAsync(string actionId, JsonElement? settings, CancellationToken cancellationToken = default);
}

internal interface IActionHost
{
    Control Control { get; }
    IDeckController Deck { get; }
    ILogger Log { get; }
    void Redraw();
    void RedrawEvery(TimeSpan interval);
    void Flash(bool success);
}
