namespace Dockhand.Device;

/// <summary>How a key image must be turned before upload, clockwise.</summary>
public enum ImageRotation { None = 0, Rotate90 = 90, Rotate180 = 180, Rotate270 = 270 }

/// <summary>
/// Everything that differs between hardware variants. Adding a model is a new entry in
/// <see cref="DeviceModels.All"/>, not new code.
/// </summary>
public sealed record DeviceModel(
    string Id,
    string Name,
    ushort VendorId,
    ushort ProductId,
    int ProtocolVersion,
    int DisplayKeys,
    int Buttons,
    int Knobs,
    int KeyImageSize,
    ImageRotation KeyImageRotation,
    bool MirrorX = false,
    bool MirrorY = false)
{
    /// <summary>HID usage page and usage of the vendor interface that carries the protocol.</summary>
    public const ushort UsagePage = 0xFFA0;
    public const ushort Usage = 0x0001;

    /// <summary>Payload size of an output report, without the report ID byte.</summary>
    public int PacketSize => ProtocolVersion >= 2 ? 1024 : 512;

    /// <summary>Protocol v3 reports key and knob releases; older firmware reports presses only.</summary>
    public bool SupportsKeyUp => ProtocolVersion >= 3;

    public override string ToString() => $"{Name} ({VendorId:X4}:{ProductId:X4}, protocol v{ProtocolVersion})";
}

public static class DeviceModels
{
    // Sources: opendeck-akp03 (src/mappings.rs) and mirajazz 0.16. ajazz-sdk 0.2.1 lists
    // 0x3002 as "AKP03E" with 60x60 images; opendeck-akp03, which is used on real hardware,
    // treats every 0x3xxx variant as protocol v3 with 64x64 images rotated 90°.
    // 0x3002 confirmed on a real deck (2026-12-22): icons and buttons work. Others are untested.
    public static readonly IReadOnlyList<DeviceModel> All =
    [
        new("akp03",      "Ajazz AKP03",          0x0300, 0x1001, 2, 6, 3, 3, 60, ImageRotation.None),
        new("akp03e",     "Ajazz AKP03E",         0x0300, 0x1002, 2, 6, 3, 3, 60, ImageRotation.None),
        new("akp03r",     "Ajazz AKP03R",         0x0300, 0x1003, 2, 6, 3, 3, 60, ImageRotation.None),
        new("akp03e-rev2","Ajazz AKP03E (rev. 2)", 0x0300, 0x3002, 3, 6, 3, 3, 64, ImageRotation.Rotate90),
        new("akp03r-rev2","Ajazz AKP03R (rev. 2)", 0x0300, 0x3003, 3, 6, 3, 3, 64, ImageRotation.Rotate90),
    ];

    public static DeviceModel? Find(ushort vendorId, ushort productId) =>
        All.FirstOrDefault(m => m.VendorId == vendorId && m.ProductId == productId);

    public static DeviceModel? FindById(string id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
}
