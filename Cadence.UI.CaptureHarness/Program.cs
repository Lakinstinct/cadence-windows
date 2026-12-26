using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Cadence.UI.CaptureHarness;

/// <summary>
/// The entry point. WinUI owns the thread, so the work is queued on the dispatcher once the application exists, and the
/// process exits with the harness's own verdict rather than with WinUI's.
///
/// Everything that can fail before the first sheet is inside a try: a run that dies in startup used to leave no captures
/// directory, no verdict and no exception file, so the only evidence was that nothing had happened. A harness that cannot
/// say why it failed is the one thing worse than a failing sheet.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var output = "captures";
        var screensOnly = false;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--capture") output = args[i + 1];
            // The screens mode: pictures of the app's own windows for a person to look at, rather than the parity sheets.
            // It writes to its own folder and its own verdict, so a screens run can never overwrite what a parity run proves.
            if (args[i] == "--screens") { output = args[i + 1]; screensOnly = true; }
        }

        var exitCode = 1;
        // A throw from a layout callback or a dispatcher callback does not come back through the try below, and on run
        // 51541026948 one did: the process died and left no verdict file at all. This handler appends the reason to the verdict
        // before the process goes, so a run that dies is still a run a person can read.
        AppDomain.CurrentDomain.UnhandledException += (_, unhandled) =>
        {
            if (unhandled.ExceptionObject is not Exception error) return;
            Console.Error.WriteLine($"harness: the run died: {error.GetType().Name}: {error.Message}");
            try
            {
                Directory.CreateDirectory(output);
                File.AppendAllText(Path.Combine(output, "startup-error.txt"), $"the run died\n\n{error}\n");
                File.AppendAllText(
                    Path.Combine(output, "verdict.txt"),
                    $"harness: FAILED - the run died before it finished: {error.GetType().Name}: {error.Message}\n");
            }
            catch (Exception)
            {
                // Nothing left to write to; the console line above is all that remains.
            }
        };

        Application.Start(startup =>
        {
            try
            {
                // The application object must exist before any XAML type is used. It is never launched: the harness
                // drives its own window. (The parameter is named `startup` rather than `_` because a lambda parameter
                // called `_` turns every `_ = ...` in the body into an assignment to it, which is how this line failed to
                // compile once.)
                var app = new HarnessApp();
                // An exception on the UI thread that no sheet caught is recorded and marked handled, so the run carries on: the
                // sheets after a throwing one still get drawn and the verdict names the one that threw. Run 51546203692 stopped at
                // sheet 94 of 224, which is a run nobody can read.
                app.UnhandledException += (_, unhandled) =>
                {
                    unhandled.Handled = true;
                    Harness.EscapedFromTheDispatcher(unhandled.Exception);
                };
            }
            catch (Exception error)
            {
                Report(output, "the application object could not be created", error);
                Environment.Exit(1);
                return;
            }

            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            queue.TryEnqueue(async () =>
            {
                try
                {
                    exitCode = await Harness.RunAsync(output, screensOnly ? Sheets.Screens() : null);
                }
                catch (Exception error)
                {
                    Report(output, "the harness could not run", error);
                    exitCode = 1;
                }
                Environment.Exit(exitCode);
            });
        });
        return exitCode;
    }

    /// <summary>Writes a failure from before the first sheet to the console and beside the captures.</summary>
    private static void Report(string output, string what, Exception error)
    {
        Console.Error.WriteLine($"harness: {what}");
        Console.Error.WriteLine(error.ToString());
        try
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "startup-error.txt"), $"{what}\n\n{error}");
        }
        catch (Exception writeFailure)
        {
            // Nothing left to report to if this fails; say it on the console, which is all that remains.
            Console.Error.WriteLine($"harness: could not write the startup error - {writeFailure.Message}");
        }
    }
}
