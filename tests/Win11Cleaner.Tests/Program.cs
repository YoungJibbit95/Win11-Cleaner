using Win11Cleaner.Tests;

var suite = new TestSuite();
ScanTests.Register(suite);
HistoryTests.Register(suite);
return await suite.RunAsync();
