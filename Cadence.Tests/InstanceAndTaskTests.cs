using Cadence.Platform;
using Xunit;

namespace Cadence.Tests;

public class InstanceAndTaskTests
{
    [Fact]
    public void TheFirstLaunchHoldsTheSessionAndASecondDoesNot()
    {
        using var home = new TestHome();
        home.Folders.Ensure();

        using var first = SingleInstance.Acquire(home.Folders);
        using var second = SingleInstance.Acquire(home.Folders);

        Assert.True(first.IsFirst);
        Assert.False(second.IsFirst);
        Assert.Equal(first.LockPath, second.LockPath);
    }

    [Fact]
    public void TheLockIsReleasedWhenTheFirstInstanceGoes()
    {
        using var home = new TestHome();
        home.Folders.Ensure();

        var first = SingleInstance.Acquire(home.Folders);
        Assert.True(first.IsFirst);
        first.Dispose();

        using var third = SingleInstance.Acquire(home.Folders);
        Assert.True(third.IsFirst);
    }

    [Fact]
    public void TheStartupTaskIsATaskSchedulerLogonTaskWithAnAbsolutePath()
    {
        var arguments = StartupTask.CreateArguments(@"C:\Users\a\AppData\Local\Cadence\Cadence.exe");
        Assert.Contains("/SC", arguments);
        Assert.Contains("ONLOGON", arguments);
        Assert.Contains("/TN", arguments);
        Assert.Contains(StartupTask.TaskName, arguments);
        Assert.Contains("\"C:\\Users\\a\\AppData\\Local\\Cadence\\Cadence.exe\"", arguments);
        Assert.DoesNotContain("/RU", arguments);
    }

    [Fact]
    public void ARelativePathIsRefusedBeforeAnythingIsRegistered()
    {
        var task = new StartupTask("Cadence.exe", (_, _) => (0, "should not run"));
        var result = task.Register();
        if (OperatingSystem.IsWindows())
        {
            Assert.False(result.Ok);
            Assert.Contains("absolute", result.Detail);
        }
        else
        {
            Assert.True(result.UnsupportedPlatform);
        }
    }

    [Fact]
    public void OnAPlatformWithoutTaskSchedulerTheAnswerSaysSo()
    {
        if (OperatingSystem.IsWindows()) return;
        var task = new StartupTask("/usr/bin/cadence");
        Assert.True(task.Query().UnsupportedPlatform);
        Assert.True(task.Remove().UnsupportedPlatform);
    }

    /// <summary>
    /// The half of the single-instance rule the lock does not cover: the second launch has to ask the first to show itself, or a person
    /// double-clicks the icon and nothing happens. This follows the shell's own order (Shell.Create signals when the lock is not ours, and
    /// App turns the signal into a window activation), and it is Windows-only because the signal is a named event; on another platform the
    /// guard inside SingleInstance answers false and the launch still exits quietly.
    /// </summary>
    [Fact]
    public void ASecondLaunchAsksTheFirstToShowItself()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var home = new TestHome();
        home.Folders.Ensure();

        using var first = SingleInstance.Acquire(home.Folders);
        Assert.True(first.IsFirst);
        using var asked = new ManualResetEventSlim(false);
        first.ActivationRequested += () => asked.Set();

        using var second = SingleInstance.Acquire(home.Folders);
        Assert.False(second.IsFirst);
        Assert.True(SingleInstance.SignalRunningInstance(), "the signal found no running instance to ask");

        Assert.True(asked.Wait(TimeSpan.FromSeconds(5)), "the second launch did not ask the first to come to the front");
    }

    /// <summary>With nothing running there is nobody to ask, and the answer says so rather than pretending it was delivered.</summary>
    [Fact]
    public void WithNothingRunningThereIsNobodyToSignal()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(SingleInstance.SignalRunningInstance($"Cadence.nobody.{Guid.NewGuid():N}"));
    }
}
