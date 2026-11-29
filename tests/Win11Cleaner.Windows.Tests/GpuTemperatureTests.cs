using System.Runtime.InteropServices;
using Win11Cleaner.Tests;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.Windows.Tests;

public static class GpuTemperatureTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("GPU temperature decodes documented tenths Celsius and rejects zero or sentinels", () =>
        {
            TestSuite.Equal<double?>(42.5, GpuTemperatureMonitor.DecodeTemperature(425));
            TestSuite.Equal<double?>(0.1, GpuTemperatureMonitor.DecodeTemperature(1));
            TestSuite.Equal<double?>(150, GpuTemperatureMonitor.DecodeTemperature(1500));
            foreach (uint raw in new uint[] { 0, 1501, 65535, uint.MaxValue })
                TestSuite.Equal<double?>(null, GpuTemperatureMonitor.DecodeTemperature(raw));
        });
        suite.Add("GPU type filter excludes software, remote, paravirtualized, prototype and test adapters", () =>
        {
            TestSuite.Assert(GpuTemperatureMonitor.IsPhysicalRenderAdapter(1));
            TestSuite.Assert(GpuTemperatureMonitor.IsPhysicalRenderAdapter(3 | (1u << 4)));
            TestSuite.Assert(!GpuTemperatureMonitor.IsPhysicalRenderAdapter(2));
            foreach (var bit in new[] { 2, 6, 7, 12, 14 })
                TestSuite.Assert(!GpuTemperatureMonitor.IsPhysicalRenderAdapter(1 | (1u << bit)));
        });
        suite.Add("GPU native query structures match the Windows x64 SDK layout", () =>
        {
            TestSuite.Equal(20, Marshal.SizeOf<GpuTemperatureMonitor.AdapterInfo>());
            TestSuite.Equal(28, Marshal.SizeOf<GpuTemperatureMonitor.DeviceIds>());
            TestSuite.Equal(64, Marshal.SizeOf<GpuTemperatureMonitor.AdapterPerfData>());
            TestSuite.Equal(56, Marshal.OffsetOf<GpuTemperatureMonitor.AdapterPerfData>("Temperature").ToInt32());
            if (IntPtr.Size == 8)
            {
                TestSuite.Equal(16, Marshal.SizeOf<GpuTemperatureMonitor.EnumAdapters>());
                TestSuite.Equal(24, Marshal.SizeOf<GpuTemperatureMonitor.QueryAdapter>());
                TestSuite.Equal(8, Marshal.OffsetOf<GpuTemperatureMonitor.QueryAdapter>("Data").ToInt32());
                TestSuite.Equal(16, Marshal.OffsetOf<GpuTemperatureMonitor.QueryAdapter>("Size").ToInt32());
            }
        });
        suite.Add("Native GPU query is bounded and returns only distinct valid readings or an explicit unavailable status", async () =>
        {
            // CI often has no physical GPU. That is a valid unsupported result,
            // not proof that a particular consumer GPU exposes its sensor.
            var result = await Task.Run(GpuTemperatureMonitor.Capture).WaitAsync(TimeSpan.FromSeconds(20));
            TestSuite.Assert(result.QueriedAt > DateTimeOffset.Now.AddMinutes(-1));
            TestSuite.Assert(!string.IsNullOrWhiteSpace(result.Notice));
            TestSuite.Assert(result.Readings.Count <= GpuTemperatureMonitor.MaximumReadings);
            TestSuite.Equal(result.Readings.Count, result.Readings.Select(row => row.AdapterId).Distinct().Count());
            TestSuite.Assert(result.Readings.All(row => row.Celsius is null or > 0 and <= 150));
            TestSuite.Assert(result.Readings.All(row => !string.IsNullOrWhiteSpace(row.Status)));
            Console.WriteLine($"GPU driver query: {result.Readings.Count} physical rows, {result.Readings.Count(row => row.Celsius.HasValue)} temperatures.");
        });
    }
}
