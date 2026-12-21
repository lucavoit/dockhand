using AjazzDeck.Device;

namespace AjazzDeck.Tests;

public class ProtocolTests
{
    private static readonly DeviceModel V2 = DeviceModels.Find(0x0300, 0x1003)!; // AKP03R
    private static readonly DeviceModel V3 = DeviceModels.Find(0x0300, 0x3003)!; // AKP03R rev. 2

    private static byte[] Padded(params byte[] start)
    {
        var report = new byte[1025];
        start.CopyTo(report, 0);
        return report;
    }

    // Expected bytes are the ones mirajazz 0.16 sends (src/device.rs).
    [Fact]
    public void Commands_match_mirajazz()
    {
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x44, 0x49, 0x53), Protocol.Initialize(1024));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x4c, 0x49, 0x47, 0x00, 0x00, 55), Protocol.Brightness(1024, 55));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x43, 0x4F, 0x4E, 0x4E, 0x45, 0x43, 0x54), Protocol.KeepAlive(1024));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x53, 0x54, 0x50), Protocol.Flush(1024));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x48, 0x41, 0x4e), Protocol.Sleep(1024));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x43, 0x4c, 0x45, 0x00, 0x00, 0x00, 0xFF), Protocol.ClearKey(1024, null));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x43, 0x4c, 0x45, 0x00, 0x00, 0x00, 0x03), Protocol.ClearKey(1024, 2));
        Assert.Equal(Padded(0x00, 0x43, 0x52, 0x54, 0x00, 0x00, 0x43, 0x4c, 0x45, 0x00, 0x00, 0x44, 0x43), Protocol.Disconnect(1024));
    }

    [Fact]
    public void Brightness_is_clamped() => Assert.Equal(100, Protocol.Brightness(1024, 250)[11]);

    [Fact]
    public void Image_announce_carries_big_endian_length_and_one_based_key()
    {
        var report = Protocol.ImageAnnounce(1024, keyIndex: 4, length: 0x1234);
        Assert.Equal(new byte[] { 0x42, 0x41, 0x54, 0x00, 0x00, 0x12, 0x34, 0x05 }, report[6..14]);
        Assert.Throws<ArgumentOutOfRangeException>(() => Protocol.ImageAnnounce(1024, 0, 70_000));
    }

    [Fact]
    public void Data_reports_are_chunked_and_padded()
    {
        var data = Enumerable.Range(0, 2500).Select(i => (byte)i).ToArray();
        var reports = Protocol.DataReports(1024, data).ToList();
        Assert.Equal(3, reports.Count);
        Assert.All(reports, r => Assert.Equal(1025, r.Length));
        Assert.All(reports, r => Assert.Equal(0, r[0]));
        Assert.Equal(data, reports.SelectMany(r => r.Skip(1)).Take(2500).ToArray());
        Assert.All(reports[2].Skip(1 + 2500 - 2048), b => Assert.Equal(0, b));
    }

    private static byte[] Input(byte code, byte state = 1, bool withReportId = false)
    {
        var r = new byte[512];
        r[0] = 0x41; r[1] = 0x43; r[2] = 0x4B; r[5] = 0x4F; r[6] = 0x4B;
        r[9] = code;
        r[10] = state;
        return withReportId ? [0x00, .. r] : r;
    }

    [Theory]
    [InlineData(0x01, ControlType.Key, 0)]
    [InlineData(0x06, ControlType.Key, 5)]
    [InlineData(0x25, ControlType.Button, 0)]
    [InlineData(0x30, ControlType.Button, 1)]
    [InlineData(0x31, ControlType.Button, 2)]
    [InlineData(0x33, ControlType.Knob, 0)]
    [InlineData(0x35, ControlType.Knob, 1)]
    [InlineData(0x34, ControlType.Knob, 2)]
    public void Presses_map_to_controls(byte code, ControlType type, int index)
    {
        var e = Protocol.ParseInput(Input(code), V2);
        Assert.Equal(new InputEvent(new Control(type, index), InputKind.Down), e);
    }

    [Theory]
    [InlineData(0x90, 0, -1)]
    [InlineData(0x91, 0, 1)]
    [InlineData(0x50, 1, -1)]
    [InlineData(0x51, 1, 1)]
    [InlineData(0x60, 2, -1)]
    [InlineData(0x61, 2, 1)]
    public void Knob_turns_have_direction(byte code, int knob, int delta) =>
        Assert.Equal(new InputEvent(Control.Knob(knob), InputKind.Turn, delta), Protocol.ParseInput(Input(code), V2));

    [Fact]
    public void Protocol_v2_reports_every_press_as_down_but_v3_reports_up()
    {
        Assert.Equal(InputKind.Down, Protocol.ParseInput(Input(0x01, state: 0), V2)!.Value.Kind);
        Assert.Equal(InputKind.Up, Protocol.ParseInput(Input(0x01, state: 0), V3)!.Value.Kind);
        Assert.Equal(InputKind.Down, Protocol.ParseInput(Input(0x01, state: 1), V3)!.Value.Kind);
    }

    [Fact]
    public void Leading_report_id_is_accepted_and_noise_is_ignored()
    {
        Assert.Equal(Control.Key(2), Protocol.ParseInput(Input(0x03, withReportId: true), V2)!.Value.Control);
        Assert.Null(Protocol.ParseInput(new byte[512], V2));
        Assert.Null(Protocol.ParseInput(Input(0x00), V2));
        Assert.Null(Protocol.ParseInput(Input(0x77), V2));
    }

    [Fact]
    public void Model_table_has_unique_usb_ids_and_v3_supports_key_up()
    {
        Assert.Equal(DeviceModels.All.Count, DeviceModels.All.Select(m => (m.VendorId, m.ProductId)).Distinct().Count());
        Assert.All(DeviceModels.All, m => Assert.Equal(m.ProtocolVersion >= 3, m.SupportsKeyUp));
        Assert.All(DeviceModels.All, m => Assert.Equal(1024, m.PacketSize));
    }
}
