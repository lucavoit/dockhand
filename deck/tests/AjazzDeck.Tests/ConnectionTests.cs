using AjazzDeck.Device;

namespace AjazzDeck.Tests;

public class ConnectionTests
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x1003)!;

    [Fact]
    public async Task Start_wakes_the_display_then_sets_brightness()
    {
        var stream = new FakeStream();
        using var connection = new DeckConnection(stream, new HidCandidate(Model, "x", null));
        connection.Start(brightness: 42);
        await Wait.Until(() => stream.Writes.Count >= 2);
        Assert.Equal((byte)'D', stream.Writes[0][6]);
        Assert.Equal(42, stream.Writes[1][11]);
    }

    [Fact]
    public async Task Frames_are_uploaded_then_committed_with_one_STP()
    {
        var stream = new FakeStream();
        using var connection = new DeckConnection(stream, new HidCandidate(Model, "x", null));
        connection.Start(50);
        var jpeg = Enumerable.Repeat((byte)7, 3000).ToArray();
        connection.QueueFrame(3, jpeg);
        await Wait.Until(() => stream.CountCommand("STP") == 1);
        var frame = Assert.Single(stream.Frames(Model.PacketSize));
        Assert.Equal(3, frame.Key);
        Assert.Equal(jpeg, frame.Jpeg);
    }

    [Fact]
    public async Task Newer_frame_for_the_same_key_wins()
    {
        var stream = new FakeStream();
        using var connection = new DeckConnection(stream, new HidCandidate(Model, "x", null));
        connection.Start(50);
        for (byte i = 1; i <= 50; i++)
            connection.QueueFrame(0, [i, i, i]);
        await Wait.Until(() => stream.Frames(Model.PacketSize).LastOrDefault().Jpeg is [50, ..]);
        Assert.True(stream.Frames(Model.PacketSize).Count <= 50); // coalesced, never more than queued
    }

    [Fact]
    public async Task Input_is_decoded_on_the_reader_thread()
    {
        var stream = new FakeStream();
        using var connection = new DeckConnection(stream, new HidCandidate(Model, "x", null));
        var inputs = new List<InputEvent>();
        connection.Input += e => { lock (inputs) inputs.Add(e); };
        connection.Start(50);
        stream.Press(0x02);
        stream.Press(0x51);
        await Wait.Until(() => { lock (inputs) return inputs.Count == 2; });
        Assert.Equal(new InputEvent(Control.Key(1), InputKind.Down), inputs[0]);
        Assert.Equal(new InputEvent(Control.Knob(1), InputKind.Turn, 1), inputs[1]);
    }

    [Fact]
    public async Task Unplugging_raises_Faulted_once()
    {
        var stream = new FakeStream();
        using var connection = new DeckConnection(stream, new HidCandidate(Model, "x", null));
        var faults = 0;
        connection.Faulted += _ => Interlocked.Increment(ref faults);
        connection.Start(50);
        stream.Unplug();
        connection.QueueFrame(0, [1]);
        await Wait.Until(() => connection.IsFaulted);
        await Task.Delay(100);
        Assert.Equal(1, faults);
    }
}
