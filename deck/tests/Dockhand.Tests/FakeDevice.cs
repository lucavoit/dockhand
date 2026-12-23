using System.Collections.Concurrent;
using Dockhand.Device;

namespace Dockhand.Tests;

/// <summary>A deck in memory: records every output report and lets tests inject input reports.</summary>
public sealed class FakeDeviceSource(DeviceModel model) : IHidDeviceSource
{
    public event EventHandler? Changed;
    public FakeStream? Stream { get; private set; }
    public bool Plugged { get; set; } = true;
    public HidCandidate Candidate { get; } = new(model, "fake://deck", "TEST");

    public IReadOnlyList<HidCandidate> Enumerate() => Plugged ? [Candidate] : [];

    /// <summary>The next opened deck fails on its first write, as one that isn't ready yet.</summary>
    public bool FailNext { get; set; }

    public IHidStream Open(HidCandidate candidate)
    {
        Stream = new FakeStream { ThrowOnWrite = FailNext };
        FailNext = false;
        return Stream;
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

public sealed class FakeStream : IHidStream
{
    private readonly BlockingCollection<byte[]> _input = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly object _gate = new();
    private readonly List<byte[]> _writes = [];

    public IReadOnlyList<byte[]> Writes { get { lock (_gate) return [.. _writes]; } }

    public bool ThrowOnWrite { get; set; }

    /// <summary>After standby: writes seem to work, but the deck shows nothing of them. Presses still arrive.</summary>
    public bool HalfDead { get; set; }

    public void Write(byte[] report)
    {
        if (HalfDead)
            return;
        if (ThrowOnWrite || _closed.IsCancellationRequested)
            throw new IOException("unplugged");
        lock (_gate)
            _writes.Add(report);
    }

    public int Read(byte[] buffer)
    {
        try
        {
            var report = _input.Take(_closed.Token);
            report.CopyTo(buffer, 0);
            return report.Length;
        }
        catch (OperationCanceledException)
        {
            throw new IOException("closed");
        }
    }

    /// <summary>Simulates the device sending "ACK\0\0OK…" with a control code and state.</summary>
    public void Press(byte code, byte state = 1)
    {
        var report = new byte[513];
        report[1] = 0x41; report[2] = 0x43; report[3] = 0x4B; // report ID 0, then ACK
        report[1 + 9] = code;
        report[1 + 10] = state;
        _input.Add(report);
    }

    public void Unplug() => _closed.Cancel();

    public void Dispose() => _closed.Cancel();

    /// <summary>Key images uploaded so far, decoded from BAT + data reports.</summary>
    public List<(int Key, byte[] Jpeg)> Frames(int packetSize)
    {
        var frames = new List<(int, byte[])>();
        var writes = Writes;
        for (var i = 0; i < writes.Count; i++)
        {
            var w = writes[i];
            if (w.Length > 9 && w[6] == (byte)'B' && w[7] == (byte)'A' && w[8] == (byte)'T')
            {
                var length = (w[11] << 8) | w[12];
                var key = w[13] - 1;
                var data = new List<byte>();
                var j = i + 1;
                while (data.Count < length)
                {
                    if (j >= writes.Count)
                        return frames; // frame still being written
                    data.AddRange(writes[j++].Skip(1).Take(Math.Min(packetSize, length - data.Count)));
                }
                frames.Add((key, data.ToArray()));
                i = j - 1;
            }
        }
        return frames;
    }

    public int CountCommand(string verb) => Writes.Count(w =>
        w.Length > 6 + verb.Length && w[1] == 0x43 && w[2] == 0x52 && w[3] == 0x54 &&
        System.Text.Encoding.ASCII.GetString(w, 6, verb.Length) == verb);
}

public static class Wait
{
    public static async Task Until(Func<bool> condition, int timeoutMs = 5000, string? because = null)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not met in time" + (because is null ? "" : ": " + because));
            await Task.Delay(20);
        }
    }
}
