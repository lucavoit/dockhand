using AjazzDeck.Device;

namespace AjazzDeck.Tests;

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

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
