using Dockhand.Core.Actions;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.ShareNot;

/// <summary>A key's picture while ShareNot records: red with the time, then "Saving". Shared by record keys and keys that open the Capture menu.</summary>
public sealed class RecordingKeyState(ShareNotClient client) : IMenuKeyState
{
    private static readonly SKColor Red = KeyCanvas.Color("#b91c1c");
    internal static readonly SKColor Accent = KeyCanvas.Color("#f87171");

    /// <summary>Under the time: what a press does, or what is going on.</summary>
    internal string Caption { get; init; } = "Recording";

    public bool IsLive => client.State != RecordState.Idle;

    public IDisposable Watch(Action redraw) => new Watcher(client, redraw);

    private sealed class Watcher : IDisposable
    {
        private readonly ShareNotClient _client;
        private readonly Action _redraw;
        private readonly Timer _seconds;
        private readonly IDisposable _watch;

        public Watcher(ShareNotClient client, Action redraw)
        {
            (_client, _redraw) = (client, redraw);
            _seconds = new Timer(_ => redraw());
            client.Changed += OnChanged;
            _watch = client.Watch();
            OnChanged();
        }

        private void OnChanged()
        {
            try
            {
                // One at a time, or an older state could stop the clock a newer one started.
                lock (_seconds)
                {
                    // Four times a second, so that the shown second is never late by much; equal pictures aren't sent.
                    var every = _client.State == RecordState.Recording ? 250 : Timeout.Infinite;
                    _seconds.Change(every, every);
                }
            }
            catch (ObjectDisposedException)
            {
                return; // the key left the deck just now
            }
            _redraw();
        }

        public void Dispose()
        {
            _client.Changed -= OnChanged;
            _watch.Dispose();
            _seconds.Dispose();
        }
    }

    /// <summary>Minutes and seconds, with hours only when there are some.</summary>
    internal static string Clock(TimeSpan time) => time < TimeSpan.Zero ? "0:00" : time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    public void Draw(KeyCanvas canvas)
    {
        if (client.State == RecordState.Saving)
        {
            canvas.Surface(Accent);
            canvas.IconAndLabel((x, y, size) => canvas.Icon("save", x, y, size, Accent), "Saving", Theme.Text, maxLines: 1);
            return;
        }
        var clock = Clock(DateTime.UtcNow - client.StartedAt);
        canvas.Canvas.Clear(Red);
        canvas.Text(clock, KeyCanvas.Center, 80, clock.Length > 5 ? 32 : 44, SKColors.White, FontWeight.Bold, exactColor: true);
        canvas.Text(Caption, KeyCanvas.Center, 114, 22, SKColors.White, FontWeight.SemiBold, exactColor: true);
    }
}
