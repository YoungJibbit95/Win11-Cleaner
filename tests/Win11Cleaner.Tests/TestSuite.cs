namespace Win11Cleaner.Tests;

public sealed class TestSuite
{
    private readonly List<(string Name, Func<Task> Run)> _tests = [];
    public void Add(string name, Action test) => _tests.Add((name, () => { test(); return Task.CompletedTask; }));
    public void Add(string name, Func<Task> test) => _tests.Add((name, test));

    public async Task<int> RunAsync()
    {
        var failures = 0;
        foreach (var (name, run) in _tests)
        {
            try { await run(); Console.WriteLine($"PASS {name}"); }
            catch (Exception error) { failures++; Console.Error.WriteLine($"FAIL {name}\n{error}"); }
        }
        Console.WriteLine($"{_tests.Count - failures}/{_tests.Count} passed");
        return failures == 0 ? 0 : 1;
    }

    public static void Assert(bool condition, string message = "Assertion failed")
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, received {actual}");
    }

    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
