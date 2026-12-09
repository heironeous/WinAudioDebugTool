using System.IO;
using AudioDeviceDebugger.Services;

namespace AudioDeviceDebugger.Tests;

public sealed class CrashLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "AudioDeviceDebugger.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Write_creates_crash_log_with_source_and_exception_details()
    {
        var ex = new InvalidOperationException("simulated failure");

        string? path = CrashLog.Write("DispatcherUnhandledException", ex, _directory, extra: "IsTerminating=False");

        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        string text = File.ReadAllText(path);
        Assert.Contains("DispatcherUnhandledException", text);
        Assert.Contains("InvalidOperationException", text);
        Assert.Contains("simulated failure", text);
        Assert.Contains("IsTerminating=False", text);
    }

    [Fact]
    public void Write_returns_null_without_throwing_when_path_is_unwritable()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_directory)!);
        File.WriteAllText(_directory, "not a directory");
        try
        {
            Assert.Null(CrashLog.Write("Test", new Exception("x"), _directory));
        }
        finally
        {
            File.Delete(_directory);
        }
    }
}
