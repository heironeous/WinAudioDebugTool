using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public class SingleInstanceTests
{
    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--theme=dark" }, false)]
    [InlineData(new[] { "--new-instance" }, true)]
    [InlineData(new[] { "--theme=light", "--NEW-INSTANCE" }, true)]
    public void AllowMultiple_recognises_new_instance_flag(string[] args, bool expected) =>
        Assert.Equal(expected, SingleInstance.AllowMultiple(args));

    [Theory]
    [InlineData(new string[0], null)]
    [InlineData(new[] { "--replacing-pid=1234" }, 1234)]
    [InlineData(new[] { "--theme=dark", "--REPLACING-PID=42" }, 42)]
    [InlineData(new[] { "--replacing-pid=abc" }, null)]
    [InlineData(new[] { "--replacing-pid=0" }, null)]
    public void ReplacingPid_parses_positive_pid(string[] args, int? expected) =>
        Assert.Equal(expected, SingleInstance.ReplacingPid(args));

    [Fact]
    public void WithoutInternalArgs_strips_replacing_pid_only() =>
        Assert.Equal(
            new[] { "--theme=dark", "--new-instance" },
            SingleInstance.WithoutInternalArgs(new[] { "--theme=dark", "--replacing-pid=99", "--new-instance" }).ToArray());

    [Fact]
    public void Second_instance_is_rejected_and_signals_the_primary()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutex = $@"Local\AudioDeviceDebugger.Test.{suffix}";
        string activate = $@"Local\AudioDeviceDebugger.Test.Activate.{suffix}";
        using var activated = new ManualResetEventSlim(false);

        using var first = SingleInstance.TryAcquire([], onActivate: () => activated.Set(), mutex, activate);
        Assert.True(first.IsPrimary);

        using var second = SingleInstance.TryAcquire([], mutexName: mutex, activateEventName: activate);
        Assert.False(second.IsPrimary);
        Assert.True(activated.Wait(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void New_instance_flag_bypasses_single_instance_lock()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutex = $@"Local\AudioDeviceDebugger.Test.{suffix}";
        string activate = $@"Local\AudioDeviceDebugger.Test.Activate.{suffix}";

        using var first = SingleInstance.TryAcquire([], mutexName: mutex, activateEventName: activate);
        using var second = SingleInstance.TryAcquire(["--new-instance"], mutexName: mutex, activateEventName: activate);

        Assert.True(first.IsPrimary);
        Assert.True(second.IsPrimary);
    }

    [Fact]
    public void Replacing_instance_waits_for_the_first_to_release_the_mutex()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string mutex = $@"Local\AudioDeviceDebugger.Test.{suffix}";
        string activate = $@"Local\AudioDeviceDebugger.Test.Activate.{suffix}";
        using var firstAcquired = new ManualResetEventSlim(false);
        bool firstWasPrimary = false;

        // Mutex ownership is thread-affine: acquire and release the first copy on its own thread.
        var firstThread = new Thread(() =>
        {
            using var first = SingleInstance.TryAcquire([], mutexName: mutex, activateEventName: activate);
            firstWasPrimary = first.IsPrimary;
            firstAcquired.Set();
            Thread.Sleep(150);
        });
        firstThread.Start();
        Assert.True(firstAcquired.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(firstWasPrimary);

        using var replacement = SingleInstance.TryAcquire(
            ["--replacing-pid=1234"],
            mutexName: mutex,
            activateEventName: activate,
            replaceTimeout: TimeSpan.FromSeconds(3));
        firstThread.Join(TimeSpan.FromSeconds(2));

        Assert.True(replacement.IsPrimary);
    }
}
