using System.Globalization;
using System.IO;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>
/// Keeps the event timeline on disk: one JSON Lines file per day (<c>events-YYYY-MM-DD.log</c>, local date of each
/// entry) in <c>%LOCALAPPDATA%\AudioDeviceDebugger</c>, in the same format as Export… → JSON Lines. Files older than
/// <see cref="KeepDays"/> days are deleted at startup.
/// </summary>
/// <remarks>
/// Writes run on the thread pool, one batch after another, so a slow disk (or a virus scanner) never stalls the UI.
/// A failure is reported once through the callback and otherwise ignored: the log must never break the app.
/// </remarks>
public sealed class EventLogFile
{
    public const int KeepDays = 14;
    private const string FilePrefix = "events-";
    private const string FileExtension = ".log";
    private const string DateFormat = "yyyy-MM-dd";

    private readonly object _lock = new();
    private readonly Action<string>? _onError;
    private Task _tail = Task.CompletedTask;
    private int _errorReported;

    public EventLogFile(Action<string>? onError = null, string? directory = null)
    {
        _onError = onError;
        Directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioDeviceDebugger");
        Enqueue(() => DeleteOldFiles(DateTime.Today));
    }

    /// <summary>The folder holding the daily files.</summary>
    public string Directory { get; }

    public static string FileName(DateTimeOffset timestamp) =>
        FilePrefix + timestamp.LocalDateTime.ToString(DateFormat, CultureInfo.InvariantCulture) + FileExtension;

    public static string FileName(DateOnly day) =>
        FilePrefix + day.ToString(DateFormat, CultureInfo.InvariantCulture) + FileExtension;

    /// <summary>Lists saved log dates available in <paramref name="directory"/>, newest first.</summary>
    public static IReadOnlyList<DateOnly> ListLogDays(string directory)
    {
        if (!System.IO.Directory.Exists(directory)) return [];
        var days = new List<DateOnly>();
        foreach (var path in System.IO.Directory.EnumerateFiles(directory, FilePrefix + "*" + FileExtension))
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            if (stem.Length <= FilePrefix.Length) continue;
            string date = stem[FilePrefix.Length..];
            if (DateOnly.TryParseExact(date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                days.Add(day);
            }
        }
        days.Sort((a, b) => b.CompareTo(a));
        return days;
    }

    /// <summary>Reads all valid events from one daily log file (oldest first in file, returned newest first).</summary>
    public static IReadOnlyList<AudioEvent> ReadDay(string directory, DateOnly day)
    {
        string path = Path.Combine(directory, FileName(day));
        if (!File.Exists(path)) return [];
        var events = new List<AudioEvent>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (EventLogExporter.TryParseJsonLine(line) is { } parsed)
                {
                    events.Add(parsed);
                }
            }
        }
        catch
        {
            // Unreadable file: return whatever was read so far.
        }
        events.Reverse();
        return events;
    }

    /// <summary>Reads events across multiple days, ordered newest first.</summary>
    public static IReadOnlyList<AudioEvent> ReadDays(string directory, IEnumerable<DateOnly> days)
    {
        var all = new List<AudioEvent>();
        foreach (var day in days.OrderByDescending(d => d))
        {
            all.AddRange(ReadDay(directory, day));
        }
        return all;
    }

    public IReadOnlyList<DateOnly> ListLogDays() => ListLogDays(Directory);

    public IReadOnlyList<AudioEvent> ReadDay(DateOnly day) => ReadDay(Directory, day);

    public IReadOnlyList<AudioEvent> ReadDays(IEnumerable<DateOnly> days) => ReadDays(Directory, days);

    /// <summary>Appends entries (oldest first) to the file of each entry's day.</summary>
    public void Append(IReadOnlyList<AudioEvent> events)
    {
        if (events.Count == 0) return;
        Enqueue(() =>
        {
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var day in events.GroupBy(e => FileName(e.Timestamp)))
            {
                AppendLinesShared(Path.Combine(Directory, day.Key), day.Select(EventLogExporter.ToJsonLine));
            }
        });
    }

    /// <summary>Appends lines with exclusive write access (<c>FileShare.Read</c>) and brief retries so a concurrent
    /// second instance (<c>--new-instance</c>) or an antivirus scanner never overlaps or loses writes.</summary>
    private static void AppendLinesShared(string path, IEnumerable<string> lines)
    {
        const int maxAttempts = 12;
        var batch = lines as IReadOnlyList<string> ?? lines.ToList();
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                    FileShare.Read | FileShare.Delete);
                using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                foreach (string line in batch)
                {
                    writer.WriteLine(line);
                }
                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(15 * attempt);
            }
        }
    }

    /// <summary>Waits (up to <paramref name="timeout"/>) for queued writes to finish; called when the app closes.</summary>
    public void Flush(TimeSpan timeout)
    {
        Task tail;
        lock (_lock) tail = _tail;
        try
        {
            tail.Wait(timeout);
        }
        catch
        {
            // Write errors are reported (or swallowed) inside the task.
        }
    }

    private void DeleteOldFiles(DateTime today)
    {
        if (!System.IO.Directory.Exists(Directory)) return;
        var oldest = today.AddDays(-(KeepDays - 1));
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, FilePrefix + "*" + FileExtension))
        {
            string date = Path.GetFileNameWithoutExtension(path)[FilePrefix.Length..];
            if (DateTime.TryParseExact(date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day < oldest)
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // Skip locked old log files so one open file doesn't abort cleanup or alert write failure.
                }
                catch (UnauthorizedAccessException)
                {
                    // Skip read-only / protected old log files.
                }
            }
        }
    }

    private void Enqueue(Action write)
    {
        lock (_lock)
        {
            _tail = _tail.ContinueWith(_ =>
            {
                try
                {
                    write();
                }
                catch (Exception ex)
                {
                    if (Interlocked.Exchange(ref _errorReported, 1) == 0)
                    {
                        _onError?.Invoke($"Couldn't write the event log to {Directory}: {ex.Message}");
                    }
                }
            }, TaskScheduler.Default);
        }
    }
}
