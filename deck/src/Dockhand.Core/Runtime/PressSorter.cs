using Dockhand.Device;

namespace Dockhand.Core.Runtime;

public enum PressKind { Press, Double, Long }

/// <summary>Which presses a control tells apart, and how fast. <paramref name="AtOnce"/> runs the normal press without waiting for the others.</summary>
public sealed record PressPlan(bool Double, bool Long, bool AtOnce, int DoubleMs, int LongMs);

/// <summary>
/// Tells press, double press and long press apart. Only for controls that have more than a normal
/// press; the others run on the first touch and never come here. It keeps no time itself: every call
/// gets the time in milliseconds and returns what to run now, and <see cref="DueAt"/> says when to call
/// <see cref="Tick"/> next. One control at a time: touching another one settles the one before.
/// </summary>
/// <typeparam name="T">What the caller wants back with a press, e.g. what was on the control when it began.</typeparam>
public sealed class PressSorter<T>
{
    private sealed record Touch(Control Control, PressPlan Plan, T Tag, long At)
    {
        public bool Held { get; set; } = true;

        /// <summary>Settled already; kept only to swallow the release.</summary>
        public bool Done { get; set; }
    }

    private Touch? _touch;

    /// <summary>The control that is held right now and since when, if holding it leads to a long press.</summary>
    public (Control Control, long Since, int LongMs)? Holding =>
        _touch is { Done: false, Held: true, Plan.Long: true } t ? (t.Control, t.At, t.Plan.LongMs) : null;

    /// <summary>True if another press of <paramref name="control"/> now would make it a double press.</summary>
    public bool ExpectsSecond(Control control, long now) =>
        _touch is { Done: false, Plan.Double: true } t && t.Control == control && now < t.At + t.Plan.DoubleMs;

    /// <summary>When <see cref="Tick"/> has something to decide, or null.</summary>
    public long? DueAt(long now)
    {
        if (_touch is not { Done: false } t)
            return null;
        var second = t.At + t.Plan.DoubleMs;
        var hold = t.At + t.Plan.LongMs;
        if (t.Plan.Double && now < second)
            return t.Held && t.Plan.Long ? Math.Min(second, hold) : second;
        return t.Held && t.Plan.Long ? hold : now;
    }

    public IReadOnlyList<(PressKind Kind, T Tag)> Down(Control control, PressPlan plan, T tag, long now)
    {
        var run = new List<(PressKind, T)>(Tick(now)); // in case the timer is late
        if (_touch is { Done: false } t)
        {
            if (t.Control == control && t.Plan.Double)
            {
                t.Done = true;
                t.Held = true;
                run.Add((PressKind.Double, t.Tag));
                return run;
            }
            run.AddRange(Settle());
        }
        _touch = new Touch(control, plan, tag, now);
        if (plan.AtOnce)
            run.Add((PressKind.Press, tag));
        return run;
    }

    /// <summary>The release. <paramref name="mine"/> is false if this control's press didn't come here.</summary>
    public IReadOnlyList<(PressKind Kind, T Tag)> Up(Control control, long now, out bool mine)
    {
        var run = Tick(now);
        mine = _touch is { Held: true } touched && touched.Control == control;
        if (!mine)
            return run;
        var t = _touch!;
        t.Held = false;
        if (t.Done)
            _touch = null;
        else if (!t.Plan.Double || now >= t.At + t.Plan.DoubleMs)
            run = [.. run, .. Settle()];
        return run;
    }

    /// <summary>Runs what the passing time decides.</summary>
    public IReadOnlyList<(PressKind Kind, T Tag)> Tick(long now)
    {
        if (_touch is not { Done: false } t)
            return [];
        if (t.Held && t.Plan.Long)
        {
            if (now < t.At + t.Plan.LongMs)
                return [];
            t.Done = true;
            return [(PressKind.Long, t.Tag)];
        }
        return t.Plan.Double && now < t.At + t.Plan.DoubleMs ? [] : Settle();
    }

    /// <summary>Another control was touched: whatever is still open was a normal press.</summary>
    public IReadOnlyList<(PressKind Kind, T Tag)> Settle()
    {
        if (_touch is not { Done: false } t)
            return [];
        Drop();
        return t.Plan.AtOnce ? [] : [(PressKind.Press, t.Tag)];
    }

    /// <summary>Forgets a press that isn't decided yet (page change, lock). A release that is still to come does nothing.</summary>
    public void Drop()
    {
        if (_touch is { Held: true } t)
            t.Done = true;
        else
            _touch = null;
    }
}
