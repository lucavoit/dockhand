using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Dockhand.Core.Configuration;

namespace Dockhand.Editor;

/// <summary>Avalonia application for "Dockhand edit". Code-only (no XAML) to stay small.</summary>
public sealed class EditorApp : Application
{
    internal static DeckPaths Paths { get; set; } = new();
    internal static bool PopupMode { get; set; }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        Ui.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = PopupMode
                ? new PopupWindow(closeAfterPress: PopupWindow.ReadSettings(Paths).CloseAfterPress)
                : new MainWindow(new EditorSession(Paths, new ActionCatalogView(secrets: Dockhand.Core.Security.SecretStore.CreateDefault(), connectDirectory: Paths.ConnectAppsDirectory)));
        base.OnFrameworkInitializationCompleted();
    }

    public static AppBuilder Build() => AppBuilder.Configure<EditorApp>().UsePlatformDetect();

    /// <summary>Entry point for "Dockhand edit". One editor at a time.</summary>
    public static int Run(DeckPaths paths, string[] args)
    {
        using var single = new Mutex(initiallyOwned: true, @"Local\Dockhand.Editor", out var first);
        if (!first)
            return 0;
        Paths = paths;
        return Build().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// Entry point for "Dockhand popup": opens the on-screen deck, or closes it when it is already
    /// open, so the same shortcut toggles it.
    /// </summary>
    public static int RunPopup(DeckPaths paths)
    {
        using var single = new Mutex(initiallyOwned: true, @"Local\Dockhand.Popup", out var first);
        using var toggle = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Dockhand.Popup.Close");
        if (!first)
        {
            toggle.Set();
            return 0;
        }
        Paths = paths;
        PopupMode = true;
        var watcher = new Thread(() =>
        {
            toggle.WaitOne();
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
                    d.MainWindow?.Close();
            });
        }) { IsBackground = true };
        watcher.Start();
        return Build().StartWithClassicDesktopLifetime([]);
    }
}
