using System.Text;

namespace AjazzDeck.Device;

/// <summary>
/// Packet builders and the input parser for the Mirabox/Ajazz "CRT" protocol.
/// Pure functions only, so everything here is unit tested without hardware.
/// Byte values follow mirajazz 0.16 (src/device.rs, src/state.rs).
/// </summary>
public static class Protocol
{
    /// <summary>"CRT\0\0", follows the report ID in every command.</summary>
    private static readonly byte[] CommandHeader = [0x43, 0x52, 0x54, 0x00, 0x00];

    /// <summary>"ACK", prefix of every valid input report (missing on protocol v0 firmware).</summary>
    private static readonly byte[] AckPrefix = [0x41, 0x43, 0x4B];

    /// <summary>Byte offsets inside an input report (without report ID).</summary>
    internal const int ControlOffset = 9;
    internal const int StateOffset = 10;

    /// <summary>
    /// Builds an output report: report ID 0x00, "CRT\0\0", <paramref name="body"/>,
    /// zero padded to 1 + <paramref name="packetSize"/> bytes.
    /// </summary>
    public static byte[] Command(int packetSize, ReadOnlySpan<byte> body)
    {
        var report = new byte[1 + packetSize];
        CommandHeader.CopyTo(report, 1);
        body.CopyTo(report.AsSpan(1 + CommandHeader.Length));
        return report;
    }

    private static byte[] Ascii(string verb, params byte[] args) => [.. Encoding.ASCII.GetBytes(verb), .. args];

    /// <summary>DIS: wake the display. Send first after opening.</summary>
    public static byte[] Initialize(int packetSize) => Command(packetSize, Ascii("DIS"));

    /// <summary>LIG: screen brightness 0–100.</summary>
    public static byte[] Brightness(int packetSize, int percent) =>
        Command(packetSize, Ascii("LIG", 0x00, 0x00, (byte)Math.Clamp(percent, 0, 100)));

    /// <summary>CONNECT: keep-alive. Without it the device returns to its idle screen.</summary>
    public static byte[] KeepAlive(int packetSize) => Command(packetSize, Ascii("CONNECT"));

    /// <summary>CLE: clear one key (zero-based) or, with null, every key.</summary>
    public static byte[] ClearKey(int packetSize, int? keyIndex) =>
        Command(packetSize, Ascii("CLE", 0x00, 0x00, 0x00, keyIndex is { } k ? (byte)(k + 1) : (byte)0xFF));

    /// <summary>STP: commit pending images (and, on v2+, a clear).</summary>
    public static byte[] Flush(int packetSize) => Command(packetSize, Ascii("STP"));

    /// <summary>HAN: screen off / sleep.</summary>
    public static byte[] Sleep(int packetSize) => Command(packetSize, Ascii("HAN"));

    /// <summary>CLE..DC: first half of a clean disconnect; follow with <see cref="Sleep"/>.</summary>
    public static byte[] Disconnect(int packetSize) => Command(packetSize, Ascii("CLE", 0x00, 0x00, 0x44, 0x43));

    /// <summary>BAT: announce a key image of <paramref name="length"/> bytes for a zero-based key.</summary>
    public static byte[] ImageAnnounce(int packetSize, int keyIndex, int length)
    {
        if (length is <= 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(length), length, "A key image must be 1..65535 bytes.");
        return Command(packetSize, Ascii("BAT", 0x00, 0x00, (byte)(length >> 8), (byte)length, (byte)(keyIndex + 1)));
    }

    /// <summary>LOG: announce a boot logo of <paramref name="length"/> bytes (protocol v2+).</summary>
    public static byte[] LogoAnnounce(int packetSize, int length) =>
        Command(packetSize, Ascii("LOG", 0x00, 0x00, (byte)(length >> 8), (byte)length));

    /// <summary>Splits image data into raw reports: report ID 0x00 + up to packetSize bytes, zero padded.</summary>
    public static IEnumerable<byte[]> DataReports(int packetSize, ReadOnlyMemory<byte> data)
    {
        for (var offset = 0; offset < data.Length; offset += packetSize)
        {
            var report = new byte[1 + packetSize];
            var chunk = data.Slice(offset, Math.Min(packetSize, data.Length - offset));
            chunk.Span.CopyTo(report.AsSpan(1));
            yield return report;
        }
    }

    /// <summary>
    /// Decodes one input report. Returns null for keep-alive acks, unknown codes and noise.
    /// Accepts the report with or without a leading report-ID byte.
    /// On firmware without key-up (v2), every press is reported as <see cref="InputKind.Down"/>;
    /// the runtime synthesises the matching Up.
    /// </summary>
    public static InputEvent? ParseInput(ReadOnlySpan<byte> report, DeviceModel model)
    {
        if (report.Length > 0 && report[0] == 0x00 && report.Length > AckPrefix.Length && report[1..].StartsWith(AckPrefix))
            report = report[1..];
        if (!report.StartsWith(AckPrefix) || report.Length <= StateOffset)
            return null;

        var code = report[ControlOffset];
        var down = !model.SupportsKeyUp || report[StateOffset] != 0;
        var press = down ? InputKind.Down : InputKind.Up;

        return code switch
        {
            >= 0x01 and <= 0x06 => new InputEvent(Control.Key(code - 1), press),
            0x25 => new InputEvent(Control.Button(0), press),
            0x30 => new InputEvent(Control.Button(1), press),
            0x31 => new InputEvent(Control.Button(2), press),
            0x90 => new InputEvent(Control.Knob(0), InputKind.Turn, -1),
            0x91 => new InputEvent(Control.Knob(0), InputKind.Turn, +1),
            0x50 => new InputEvent(Control.Knob(1), InputKind.Turn, -1),
            0x51 => new InputEvent(Control.Knob(1), InputKind.Turn, +1),
            0x60 => new InputEvent(Control.Knob(2), InputKind.Turn, -1),
            0x61 => new InputEvent(Control.Knob(2), InputKind.Turn, +1),
            0x33 => new InputEvent(Control.Knob(0), press),
            0x35 => new InputEvent(Control.Knob(1), press),
            0x34 => new InputEvent(Control.Knob(2), press),
            _ => null,
        };
    }
}
