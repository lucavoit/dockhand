using Dockhand.Device;

namespace Dockhand.Tests;

public class FrameCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly DeviceModel Model = DeviceModels.All[0];

    [Fact]
    public void Frames_and_last_page_round_trip()
    {
        var cache = new FrameCache(_dir);
        cache.Save(Model, "main", 0, [1, 2, 3]);
        cache.Save(Model, "main", 5, [9]);
        cache.Save(Model, "other/page", 1, [4]); // odd page names are sanitised
        cache.SaveLastPage(Model, "other/page");

        var frames = cache.Load(Model, "main");
        Assert.Equal([1, 2, 3], frames[0]);
        Assert.Equal([9], frames[5]);
        Assert.Equal(2, frames.Count);
        Assert.Equal([4], cache.Load(Model, "other/page")[1]);
        Assert.Equal("other/page", cache.LoadLastPage(Model));

        cache.Delete(Model, "main", 0);
        Assert.False(cache.Load(Model, "main").ContainsKey(0));
    }

    [Fact]
    public void Missing_cache_is_empty_not_an_error()
    {
        var cache = new FrameCache(_dir);
        Assert.Empty(cache.Load(Model, "nothing"));
        Assert.Null(cache.LoadLastPage(Model));
    }

    [Fact]
    public async Task Reading_and_writing_at_once_never_fails()
    {
        var cache = new FrameCache(_dir);
        var frames = Enumerable.Range(1, 4).Select(i => Enumerable.Repeat((byte)i, 5000).ToArray()).ToArray();
        await Task.WhenAll(frames.Select(f => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                cache.Save(Model, "main", 0, f);
                Assert.Single(cache.Load(Model, "main")[0].Distinct()); // never half of one and half of another
            }
        })));
        cache.Save(Model, "main", 0, frames[2]);
        Assert.Equal(frames[2], cache.Load(Model, "main")[0]);
    }

    [Fact]
    public void A_file_held_by_another_program_is_no_error()
    {
        var cache = new FrameCache(_dir);
        cache.Save(Model, "main", 0, [1]);
        var file = Directory.GetFiles(_dir, "key1.jpg", SearchOption.AllDirectories).Single();
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            cache.Save(Model, "main", 0, [2]);
            cache.Delete(Model, "main", 0);
            _ = cache.Load(Model, "main");
        }
        cache.Save(Model, "main", 0, [3]);
        Assert.Equal([3], cache.Load(Model, "main")[0]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
