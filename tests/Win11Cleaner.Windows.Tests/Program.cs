using Win11Cleaner.Tests;
using Win11Cleaner.Windows.Tests;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Run Windows integration tests on Windows.");
var suite = new TestSuite();
MonitoringTests.Register(suite);
CleanupTests.Register(suite);
return await suite.RunAsync();
