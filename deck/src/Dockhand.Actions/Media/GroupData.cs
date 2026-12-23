using Dockhand.Actions.Desktop;
using Dockhand.Core.Configuration;

namespace Dockhand.Actions.Media;

/// <summary>Live data for key groups: PC readings and the song that plays (see <see cref="IGroupData"/>).</summary>
public sealed class GroupData(NowPlayingService media) : IGroupData
{
    public void Prepare(string show)
    {
        if (show == GroupOptions.MediaKind)
            _ = media.EnsureStartedAsync();
    }

    public IReadOnlyList<GroupMetric> Metrics()
    {
        var s = SystemStats.Read();
        var list = new List<GroupMetric>();
        void Add(string label, double? value, string unit, double max = 100)
        {
            if (value is { } v)
                list.Add(new GroupMetric(label, v, unit, max));
        }
        Add("CPU", s.Cpu, "%");
        Add("RAM", s.Ram, "%");
        Add("GPU", s.Gpu, "%");
        Add("Disk C", SystemStats.DiskUsed("C:"), "%");
        Add("Temp", s.TemperatureC, "°");
        Add("Down MB/s", s.DownBytesPerSecond / 1e6, "MB/s", 12);
        return list;
    }

    public GroupTrack? Track() => media.Find(null) is { } t
        ? new GroupTrack(t.Title, t.Artist, t.Cover, t.Playing, t.PositionNow, t.Length)
        : null;
}
