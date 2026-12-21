using HidSharp;
using HidSharp.Reports;

namespace AjazzDeck.Device;

/// <summary>Real USB access through HidSharp (Windows, Linux hidraw, macOS).</summary>
public sealed class HidSharpDeviceSource : IHidDeviceSource, IDisposable
{
    private const uint VendorUsage = ((uint)DeviceModel.UsagePage << 16) | DeviceModel.Usage;

    public HidSharpDeviceSource() => DeviceList.Local.Changed += OnChanged;

    public event EventHandler? Changed;

    private void OnChanged(object? sender, DeviceListChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    public IReadOnlyList<HidCandidate> Enumerate()
    {
        var result = new List<HidCandidate>();
        foreach (var device in DeviceList.Local.GetHidDevices())
        {
            var model = DeviceModels.Find((ushort)device.VendorID, (ushort)device.ProductID);
            if (model is null || !IsVendorInterface(device))
                continue;
            result.Add(new HidCandidate(model, device.DevicePath, TryGetSerial(device)));
        }
        return result;
    }

    public IHidStream Open(HidCandidate candidate)
    {
        var device = DeviceList.Local.GetHidDevices()
            .FirstOrDefault(d => d.DevicePath == candidate.Path)
            ?? throw new IOException($"{candidate.Model.Name} is no longer connected.");

        var config = new OpenConfiguration();
        config.SetOption(OpenOption.Exclusive, true);   // fail fast if the vendor app holds it
        config.SetOption(OpenOption.Interruptible, true);
        var stream = device.Open(config);
        stream.ReadTimeout = Timeout.Infinite;
        stream.WriteTimeout = 2000;
        return new Stream(stream, device.GetMaxOutputReportLength());
    }

    private static bool IsVendorInterface(HidDevice device)
    {
        try
        {
            return device.GetReportDescriptor().DeviceItems
                .Any(item => item.Usages.GetAllValues().Contains(VendorUsage));
        }
        catch
        {
            return false; // descriptor unreadable: not ours, or no permission
        }
    }

    private static string? TryGetSerial(HidDevice device)
    {
        try { return device.GetSerialNumber(); } catch { return null; }
    }

    public void Dispose() => DeviceList.Local.Changed -= OnChanged;

    private sealed class Stream(HidStream inner, int maxOutputLength) : IHidStream
    {
        public void Write(byte[] report)
        {
            // HidSharp wants exactly the descriptor's output report length (report ID included).
            if (maxOutputLength > 0 && report.Length != maxOutputLength)
                Array.Resize(ref report, maxOutputLength);
            inner.Write(report);
        }

        public int Read(byte[] buffer) => inner.Read(buffer, 0, buffer.Length);

        public void Dispose() => inner.Dispose();
    }
}
