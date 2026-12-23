using Dockhand.Core.Runtime;
using Dockhand.Device;

namespace Dockhand.Tests;

/// <summary>Press, double press and long press, by the clock: a double is 300 ms, a long press 500 ms.</summary>
public sealed class PressSorterTests
{
    private readonly PressSorter<string> _sorter = new();
    private readonly List<string> _ran = [];
    private static readonly Control K = Control.Key(0), Other = Control.Key(1);

    private static PressPlan Plan(bool twice = true, bool hold = true, bool atOnce = false) => new(twice, hold, atOnce, 300, 500);

    private void Down(long at, PressPlan plan, Control? control = null) =>
        Add(at, _sorter.Down(control ?? K, plan, (control ?? K).ToString(), at));

    private bool Up(long at, Control? control = null)
    {
        Add(at, _sorter.Up(control ?? K, at, out var mine));
        return mine;
    }

    private void Add(long at, IReadOnlyList<(PressKind Kind, string Tag)> run) => _ran.AddRange(run.Select(r => $"{at} {r.Tag} {r.Kind}"));

    /// <summary>Lets the time pass as the runtime does: only at the moments the sorter asks for.</summary>
    private void Until(long end, long from)
    {
        for (var now = from; _sorter.DueAt(now) is { } due && due <= end; now = Math.Max(due, now + 1))
            Add(Math.Max(due, now), _sorter.Tick(Math.Max(due, now)));
    }

    [Fact]
    public void A_single_press_runs_when_no_second_one_followed()
    {
        Down(0, Plan());
        Assert.True(Up(80));
        Until(1000, 80);
        Assert.Equal(["300 key1 Press"], _ran);
    }

    [Fact]
    public void A_second_touch_in_time_is_a_double_press_and_nothing_else()
    {
        Down(0, Plan());
        Up(80);
        Assert.True(_sorter.ExpectsSecond(K, 200));
        Down(200, Plan());
        Until(2000, 200); // even when the second press is held
        Assert.True(Up(2000));
        Assert.Equal(["200 key1 Double"], _ran);
        Down(3000, Plan()); // and the next press starts fresh
        Up(3080);
        Until(4000, 3080);
        Assert.Equal("3300 key1 Press", _ran[^1]);
    }

    [Fact]
    public void Holding_runs_the_long_press_while_still_held()
    {
        Down(0, Plan());
        Assert.Equal((K, 0, 500), _sorter.Holding);
        Until(2000, 0);
        Assert.Null(_sorter.Holding);
        Assert.True(Up(2000));
        Assert.Equal(["500 key1 Long"], _ran);
    }

    [Fact]
    public void Letting_go_between_the_two_times_is_a_normal_press()
    {
        Down(0, Plan());
        Until(400, 0);
        Assert.Empty(_ran);
        Up(400);
        Assert.Equal(["400 key1 Press"], _ran);
    }

    [Fact]
    public void With_only_a_long_press_the_normal_one_runs_on_release()
    {
        Down(0, Plan(twice: false));
        Up(90);
        Assert.Equal(["90 key1 Press"], _ran);
        Assert.False(_sorter.ExpectsSecond(K, 100));
    }

    [Fact]
    public void With_only_a_double_press_holding_is_a_normal_press()
    {
        Down(0, Plan(hold: false));
        Assert.Null(_sorter.Holding);
        Until(1000, 0);
        Assert.True(Up(1000));
        Assert.Equal(["300 key1 Press"], _ran);
    }

    [Fact]
    public void At_once_the_normal_press_runs_first_and_the_others_still_follow()
    {
        Down(0, Plan(atOnce: true));
        Up(80);
        Down(200, Plan(atOnce: true));
        Up(260);
        Down(1000, Plan(atOnce: true));
        Until(1800, 1000);
        Up(1800);
        Down(3000, Plan(atOnce: true));
        Up(3050);
        Until(4000, 3050);
        Assert.Equal(["0 key1 Press", "200 key1 Double", "1000 key1 Press", "1500 key1 Long", "3000 key1 Press"], _ran);
    }

    [Fact]
    public void Another_control_settles_the_open_press_first()
    {
        Down(0, Plan());
        Up(50);
        Down(100, Plan(), Other);
        Assert.Equal(["100 key1 Press"], _ran);
        Assert.False(Up(120)); // not the control that is held
        Up(150, Other);
        Until(1000, 150);
        Assert.Equal(["100 key1 Press", "400 key2 Press"], _ran);
    }

    [Fact]
    public void A_dropped_press_runs_nothing_and_still_takes_its_release()
    {
        Down(0, Plan());
        _sorter.Drop();
        Until(1000, 0);
        Assert.True(Up(1000));
        Assert.False(Up(1001));
        Assert.Empty(_ran);
    }

    [Fact]
    public void A_deck_without_releases_still_has_double_presses()
    {
        Down(0, Plan(hold: false));
        Down(200, Plan(hold: false));
        Down(1000, Plan(hold: false));
        Until(2000, 1000);
        Assert.Equal(["200 key1 Double", "1300 key1 Press"], _ran);
    }
}
