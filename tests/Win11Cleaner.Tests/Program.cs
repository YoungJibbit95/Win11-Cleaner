using Win11Cleaner.Tests;

var suite = new TestSuite();
ScanTests.Register(suite);
return await suite.RunAsync();
