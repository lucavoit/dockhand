using Dockhand.Core.Runtime;
using Dockhand.Device;

namespace Dockhand.Tests;

public sealed class KnobFilterTests
{
    private readonly KnobFilter _filter = new();

    private bool Down(long at, int knob = 0) => _filter.Accept(new InputEvent(Control.Knob(knob), InputKind.Down), at);
    private bool Up(long at, int knob = 0) => _filter.Accept(new InputEvent(Control.Knob(knob), InputKind.Up), at);
    private bool Turn(long at, int knob = 0) => _filter.Accept(new InputEvent(Control.Knob(knob), InputKind.Turn, 1), at);

    [Fact]
    public void A_bouncing_contact_counts_as_one_press()
    {
        Assert.True(Down(0));
        Assert.False(Up(8)); // not let go yet: a knob held for a long press must not end here
        Assert.False(Down(15));
        Assert.True(Up(120));

        // Bounce when letting go after a long press.
        Assert.True(Down(1000));
        Assert.True(Up(1800));
        Assert.False(Down(1810));
        Assert.False(Up(1815));
    }

    [Fact]
    public void Quick_real_presses_and_a_lost_release_still_work()
    {
        Assert.True(Down(0));
        Assert.True(Up(70));
        Assert.True(Down(150)); // a fast double press
        Assert.True(Up(220));
        Assert.True(Down(1000));
        Assert.True(Down(2000)); // the release in between never arrived
        Assert.True(Turn(3000));
    }

    [Fact]
    public void A_slip_while_pressing_is_not_a_turn()
    {
        Assert.True(Turn(0));
        Assert.True(Down(1000));
        Assert.False(Turn(1030));
        Assert.True(Up(1100));
        Assert.False(Turn(1150));
        Assert.True(Turn(1150, knob: 1)); // other knobs are not affected
        Assert.True(Turn(1500));
    }

    [Fact]
    public void Keys_and_buttons_are_not_filtered()
    {
        foreach (var control in new[] { Control.Key(0), Control.Button(0) })
        {
            Assert.True(_filter.Accept(new InputEvent(control, InputKind.Down), 0));
            Assert.True(_filter.Accept(new InputEvent(control, InputKind.Down), 1));
        }
    }
}
