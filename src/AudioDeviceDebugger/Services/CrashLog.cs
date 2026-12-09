using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace AudioDeviceDebugger.Services;

/// <summary>
/// Writes unhandled-exception diagnostics to <c>%LOCALAPPDATA%\AudioDeviceDebugger\crash.log</c> so crashes on
/// background threads, unobserved tasks, or the WPF dispatcher leave an actionable trace. Never throws.
/// </summary>
public static class CrashLog
{
    public const string FileName = "crash.log";
    private const string PreviousFileName = "crash.prev.log";
    private const long MaxBytes = 1024 * 1024; // 1 MB rotation cap

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioDeviceDebugger");

    /// <summary>Appends a crash record to <c>crash.log</c> and returns its full path, or null if writing failed.</summary>
    public static string? Write(string source, Exception? exception, string? directory = null, string? extra = null)
    {
        try
        {
            string dir = directory ?? DefaultDirectory;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, FileName);
            RotateIfLarge(path, Path.Combine(dir, PreviousFileName));

            string entry = FormatEntry(source, exception, extra);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    writer.Write(entry);
                    writer.Flush();
                    return path;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(20 * attempt);
                }
            }
        }
        catch
        {
            return null;
        }
    }

    internal static string FormatEntry(string source, Exception? exception, string? extra = null)
    {
        var assembly = typeof(CrashLog).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";

        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.Append("Time:    ").AppendLine(DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture));
        sb.Append("Source:  ").AppendLine(source);
        sb.Append("App:     AudioDeviceDebugger ").AppendLine(version);
        sb.Append("Runtime: .NET ").AppendLine(Environment.Version.ToString());
        sb.Append("OS:      ").AppendLine(Environment.OSVersion.ToString());
        if (!string.IsNullOrWhiteSpace(extra))
        {
            sb.Append("Note:    ").AppendLine(extra);
        }
        sb.AppendLine(exception?.ToString() ?? "(no exception object)");
        sb.AppendLine();
        return sb.ToString();
    }

    private static void RotateIfLarge(string path, string previousPath)
    {
        if (!File.Exists(path)) return;
        if (new FileInfo(path).Length < MaxBytes) return;
        try
        {
            File.Move(path, previousPath, overwrite: true);
        }
        catch
        {
            // Keep appending if rotation is momentarily blocked.
        }
    }
}
