using Win11Cleaner.Tests;
using Win11Cleaner.Windows.Tests;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Run Windows integration tests on Windows.");
if (args.Length == 1 && args[0] == "--background-test-helper")
{
    Thread.Sleep(TimeSpan.FromSeconds(45));
    return 0;
}
var suite = new TestSuite();
MonitoringTests.Register(suite);
GpuTemperatureTests.Register(suite);
CleanupTests.Register(suite);
BackgroundTests.Register(suite);
StartupTests.Register(suite);
return await suite.RunAsync();
