namespace AjazzDeck.Device;

/// <summary>A HID interface that matched a known <see cref="DeviceModel"/>.</summary>
public sealed record HidCandidate(DeviceModel Model, string Path, string? SerialNumber);

/// <summary>Finds and opens devices. Abstracted so tests and a virtual deck can stand in for USB.</summary>
public interface IHidDeviceSource
{
    /// <summary>Raised when devices are plugged in or removed.</summary>
    event EventHandler? Changed;

    IReadOnlyList<HidCandidate> Enumerate();

    IHidStream Open(HidCandidate candidate);
}

/// <summary>An open HID interface. Both calls block; the connection runs them on its own threads.</summary>
public interface IHidStream : IDisposable
{
    /// <summary>Writes one output report (report ID first).</summary>
    void Write(byte[] report);

    /// <summary>Blocks until an input report arrives and returns its length. Throws when the device is gone.</summary>
    int Read(byte[] buffer);
}
