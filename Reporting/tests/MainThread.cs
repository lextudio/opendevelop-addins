using System.Collections.Concurrent;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>
/// Keeps the main thread for the design surfaces and runs xUnit on another one. OpenAvalon's Windows Forms platform belongs to the
/// main thread, and a design surface asks it for the clipboard on every change of the selection: from another thread, that waits
/// until the main thread answers, which it never does while it waits for the tests.
/// </summary>
static class MainThread
{
    static readonly BlockingCollection<Action> work = new();

    [STAThread]
    static int Main(string[] args)
    {
        var tests = Task.Run(() => Xunit.Runner.InProc.SystemConsole.ConsoleRunner.Run(args));
        tests.ContinueWith(_ => work.CompleteAdding(), TaskScheduler.Default);
        foreach (var action in work.GetConsumingEnumerable())
            action();
        return tests.GetAwaiter().GetResult();
    }

    /// <summary>Runs the action on the main thread; its exception comes back to the caller.</summary>
    public static void Run(Action action)
    {
        var done = new TaskCompletionSource();
        work.Add(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        });
        done.Task.GetAwaiter().GetResult();
    }
}
