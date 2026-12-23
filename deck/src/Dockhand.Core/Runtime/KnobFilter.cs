using Dockhand.Device;

namespace Dockhand.Core.Runtime;

/// <summary>
/// Cleans up what a knob really sends when it is pressed. Its contact can bounce, so one press
/// arrives as two, which mutes and unmutes. And pressing often turns it a tick, where the volume
/// step unmutes again, because Windows unmutes on a volume key. Only for input from the device;
/// clicks in the editor, on-screen deck and phone remote don't need it.
/// </summary>
internal sealed class KnobFilter
{
    /// <summary>Faster than anyone presses twice.</summary>
    internal const long PressGapMs = 100;
    internal const long ReleaseGapMs = 40;

    /// <summary>
    /// A release this soon is the contact bouncing, not a finger: the one after the bounce counts. Without
    /// this, a knob held for a long press would seem to be let go at once.
    /// </summary>
    internal const long BounceMs = 20;

    /// <summary>How long after a press or release a turn counts as a slip.</summary>
    internal const long TurnAfterPressMs = 400;
    internal const long TurnAfterReleaseMs = 200;

    private sealed class State
    {
        public long Down = long.MinValue / 2;
        public long Up = long.MinValue / 2;
        public bool IgnoreUp;
        public bool Bounced;
    }

    private readonly Dictionary<int, State> _knobs = [];

    /// <summary>False if the event should be dropped. <paramref name="now"/> is in milliseconds.</summary>
    public bool Accept(InputEvent input, long now)
    {
        if (input.Control.Type != ControlType.Knob)
            return true;
        if (!_knobs.TryGetValue(input.Control.Index, out var knob))
            _knobs[input.Control.Index] = knob = new State();
        switch (input.Kind)
        {
            case InputKind.Down:
                if (now - knob.Down < PressGapMs || now - knob.Up < ReleaseGapMs)
                {
                    knob.IgnoreUp = !knob.Bounced; // after a bounce, the next release is the real one
                    knob.Bounced = false;
                    return false;
                }
                knob.IgnoreUp = knob.Bounced = false;
                knob.Down = now;
                return true;
            case InputKind.Up when !knob.IgnoreUp && now - knob.Down < BounceMs:
                knob.Bounced = true;
                return false;
            case InputKind.Up:
                knob.Up = now;
                return !knob.IgnoreUp;
            default:
                return now - knob.Down >= TurnAfterPressMs && now - knob.Up >= TurnAfterReleaseMs;
        }
    }
}
