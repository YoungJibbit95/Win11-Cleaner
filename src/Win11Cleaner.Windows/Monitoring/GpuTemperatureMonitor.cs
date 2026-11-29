using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Win11Cleaner.Windows.Monitoring;

public sealed record GpuTemperatureReading(string AdapterId, string Label, double? Celsius, string Status);
public sealed record GpuTemperatureSnapshot(DateTimeOffset QueriedAt, IReadOnlyList<GpuTemperatureReading> Readings, string Notice);

/// <summary>
/// One explicitly requested, read-only WDDM snapshot. No device creation, vendor
/// commands, sensor driver, background polling, fan/clock/power setters or elevation.
/// A driver's cached temperature may be older than this query.
/// </summary>
[SupportedOSPlatform("windows")]
public static class GpuTemperatureMonitor
{
    private const uint MaximumAdapters = 32;
    private const uint MaximumPhysicalAdapters = 16;
    internal const int MaximumReadings = 64;

    public static GpuTemperatureSnapshot Capture()
    {
        var readings = new List<GpuTemperatureReading>();
        try
        {
            return CaptureNative(readings);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or ExternalException)
        {
            return new(DateTimeOffset.Now, [], "Die Windows-Grafiktreiberschnittstelle ist nicht verfügbar.");
        }
    }

    private static GpuTemperatureSnapshot CaptureNative(List<GpuTemperatureReading> readings)
    {
        var inventory = new EnumAdapters();
        if (D3DKMTEnumAdapters2(ref inventory) != 0 || inventory.Count == 0)
            return new(DateTimeOffset.Now, [], "Windows meldet keine abfragbaren Grafikadapter.");
        if (inventory.Count > MaximumAdapters)
            return new(DateTimeOffset.Now, [], "Adapterlimit erreicht. Keine Sensorabfrage durchgeführt.");

        var capacity = checked((int)inventory.Count);
        var stride = Marshal.SizeOf<AdapterInfo>();
        var buffer = Marshal.AllocHGlobal(capacity * stride);
        var handles = new HashSet<uint>();
        var skipped = 0;
        var truncated = false;
        try
        {
            Marshal.Copy(new byte[capacity * stride], 0, buffer, capacity * stride);
            inventory = new() { Count = (uint)capacity, Adapters = buffer };
            if (D3DKMTEnumAdapters2(ref inventory) != 0)
                return new(DateTimeOffset.Now, [], "Grafikadapter konnten nicht vollständig ermittelt werden. Bitte erneut versuchen.");

            // Successful enumeration transfers ownership of every returned handle.
            // Collect all of them before making further native calls.
            var adapters = new List<AdapterInfo>();
            for (var index = 0; index < Math.Min(capacity, (long)inventory.Count); index++)
            {
                var adapter = Marshal.PtrToStructure<AdapterInfo>(IntPtr.Add(buffer, index * stride));
                if (adapter.Handle != 0)
                {
                    handles.Add(adapter.Handle);
                    adapters.Add(adapter);
                }
            }
            if (inventory.Count > (uint)capacity)
                return new(DateTimeOffset.Now, [], "Windows meldet eine ungültige Adapteranzahl.");

            var seen = new HashSet<(uint Low, int High)>();
            foreach (var adapter in adapters)
            {
                if (!seen.Add((adapter.LuidLow, adapter.LuidHigh))) continue;
                var type = new UInt32Value();
                if (!Query(adapter.Handle, 15, ref type) || !IsPhysicalRenderAdapter(type.Value))
                {
                    skipped++;
                    continue;
                }

                var count = new UInt32Value();
                if (!Query(adapter.Handle, 30, ref count) || count.Value == 0 || count.Value > MaximumPhysicalAdapters)
                {
                    skipped++;
                    continue;
                }
                if (readings.Count + count.Value > MaximumReadings)
                {
                    truncated = true;
                    continue;
                }

                for (uint physical = 0; physical < count.Value; physical++)
                {
                    var id = $"{unchecked((uint)adapter.LuidHigh):X8}:{adapter.LuidLow:X8}/{physical}";
                    var device = new DeviceIds { PhysicalAdapterIndex = physical };
                    var deviceKnown = Query(adapter.Handle, 31, ref device)
                        && device.VendorId is > 0 and <= 0xFFFF
                        && device.DeviceId is > 0 and <= 0xFFFF;
                    var label = deviceKnown
                        ? $"{VendorName(device.VendorId)} · PCI {device.VendorId:X4}:{device.DeviceId:X4} · Adapter {id}"
                        : $"Grafikadapter {id}";

                    var counters = new AdapterPerfData { PhysicalAdapterIndex = physical, Temperature = uint.MaxValue };
                    // Only the documented main-temperature field is consumed.
                    // The other fields returned by this fixed-layout query are ignored.
                    var celsius = Query(adapter.Handle, 62, ref counters)
                        && counters.PhysicalAdapterIndex == physical ? DecodeTemperature(counters.Temperature) : null;
                    readings.Add(new(id, label, celsius, celsius.HasValue
                        ? "Vom Grafiktreiber gemeldet" : "Nicht verfügbar (Treiber/Sensor)"));
                }
            }

            var notice = readings.Count == 0 ? "Kein geeigneter physischer Grafikadapter mit abfragbarer Sensor-Schnittstelle gefunden."
                : $"{readings.Count} physische Adapter abgefragt · {readings.Count(row => row.Celsius.HasValue)} Temperaturwerte verfügbar.";
            if (skipped > 0) notice += $" {skipped} logische Adapter nicht unterstützt oder ausgeschlossen.";
            if (truncated) notice += " Teilergebnis: Sensorlimit erreicht.";
            return new(DateTimeOffset.Now, readings.AsReadOnly(), notice);
        }
        finally
        {
            foreach (var handle in handles)
            {
                var close = new CloseAdapter { Handle = handle };
                _ = D3DKMTCloseAdapter(ref close);
            }
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static double? DecodeTemperature(uint tenthsCelsius)
        // Zero is commonly an unsupported/empty field. Conservatively omit it,
        // sentinels and values above 150 C rather than inventing a live reading.
        => tenthsCelsius is > 0 and <= 1500 ? tenthsCelsius / 10.0 : null;

    internal static bool IsPhysicalRenderAdapter(uint flags)
        // D3DKMT_ADAPTERTYPE: render bit 0; software 2, indirect display 6,
        // paravirtualized 7, prototype 12, test-only 14.
        => (flags & 1u) != 0 && (flags & ((1u << 2) | (1u << 6) | (1u << 7) | (1u << 12) | (1u << 14))) == 0;

    private static string VendorName(uint vendor) => vendor switch
    {
        0x10DE => "NVIDIA",
        0x1002 => "AMD",
        0x8086 => "Intel",
        _ => "GPU"
    };

    private static bool Query<T>(uint handle, uint type, ref T value) where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.StructureToPtr(value, buffer, false);
            var query = new QueryAdapter { Handle = handle, Type = type, Data = buffer, Size = (uint)size };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return false;
            value = Marshal.PtrToStructure<T>(buffer);
            return true;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // Windows SDK d3dkmthk.h: D3DKMT_HANDLE is UINT, LUID is DWORD + LONG.
    [StructLayout(LayoutKind.Sequential)]
    internal struct EnumAdapters { public uint Count; public IntPtr Adapters; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct AdapterInfo
    {
        public uint Handle;
        public uint LuidLow;
        public int LuidHigh;
        public uint NumSources;
        public int PreferredRegions;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryAdapter { public uint Handle; public uint Type; public IntPtr Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CloseAdapter { public uint Handle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct UInt32Value { public uint Value; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceIds
    {
        public uint PhysicalAdapterIndex;
        public uint VendorId;
        public uint DeviceId;
        public uint SubVendorId;
        public uint SubSystemId;
        public uint RevisionId;
        public uint BusType;
    }

    // D3DKMT_ADAPTER_PERFDATA uses 64-bit aligned counters. The full native
    // record is 64 bytes; the main-temperature ULONG is at byte offset 56.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct AdapterPerfData
    {
        [FieldOffset(0)] public uint PhysicalAdapterIndex;
        [FieldOffset(56)] public uint Temperature;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTEnumAdapters2(ref EnumAdapters inventory);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter query);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTCloseAdapter(ref CloseAdapter adapter);
}
