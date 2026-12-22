using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AudioDeviceDebugger.Services;

/// <summary>One audio engine glitch/dropout captured from Windows' <c>Microsoft-Windows-Audio</c> ETW provider.</summary>
public sealed record AudioGlitchEvent(
    DateTimeOffset Timestamp,
    ushort EventId,
    int ProcessId,
    string? ProcessName,
    string? DeviceId,
    string Description);

public interface IAudioGlitchMonitor : IDisposable
{
    bool IsRunning { get; }
    int TotalGlitches { get; }
    IReadOnlyDictionary<string, int> CountsByTarget { get; }

    event EventHandler<AudioGlitchEvent>? GlitchDetected;
    event EventHandler<string>? ErrorOccurred;

    void Start();
    void Stop();
    void ResetCounts();
}

/// <summary>Pure classification, endpoint-ID extraction, and counting helpers for audio ETW glitch events.</summary>
public static partial class AudioGlitchClassifier
{
    /// <summary>Official ETW provider GUID for <c>Microsoft-Windows-Audio</c> (used by WPA audio glitch analysis).</summary>
    public static readonly Guid MicrosoftWindowsAudioProvider = new("AE4BD3BE-F36F-45B6-8D21-BDD6FB832853");

    private static readonly HashSet<ushort> KnownGlitchEventIds = [45, 46, 65, 100, 101, 102, 103, 104];

    private static readonly string[] GlitchKeywords =
    [
        "glitch", "underrun", "overrun", "starv", "overwrite", "dropout", "discontinuity", "buffer loss",
    ];

    /// <summary>True when a <c>Microsoft-Windows-Audio</c> ETW event represents an audio glitch/dropout.</summary>
    public static bool IsGlitchEvent(ushort eventId, string? taskName, string? eventMessage)
    {
        if (KnownGlitchEventIds.Contains(eventId)) return true;
        foreach (string kw in GlitchKeywords)
        {
            if (!string.IsNullOrEmpty(taskName) && taskName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(eventMessage) && eventMessage.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Extracts an MMDevice endpoint ID (<c>{0.0.0.00000000}.{guid}</c>) if present in text.</summary>
    public static string? ExtractEndpointId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = EndpointIdRegex().Match(text);
        return match.Success ? match.Value : null;
    }

    /// <summary>Scans raw ETW <c>UserData</c> bytes for a UTF-16LE MMDevice endpoint ID.</summary>
    public static string? ExtractEndpointIdFromUserData(ReadOnlySpan<byte> userData)
    {
        if (userData.Length < 110) return null; // "{0.0.0.00000000}.{36-char-guid}" = 55 UTF-16 chars = 110 bytes
        int evenLen = userData.Length & ~1;
        string decoded = System.Text.Encoding.Unicode.GetString(userData[..evenLen]);
        return ExtractEndpointId(decoded);
    }

    /// <summary>Builds a concise human-readable timeline description for a glitch event.</summary>
    public static string FormatDescription(ushort eventId, string? taskName, string? eventMessage, int processId, string? processName)
    {
        string label = !string.IsNullOrWhiteSpace(taskName) ? taskName.Trim()
            : !string.IsNullOrWhiteSpace(eventMessage) ? eventMessage.Trim()
            : eventId switch
            {
                45 => "Audio engine glitch",
                46 => "Audio render stream glitch",
                65 => "Audio capture/endpoint glitch",
                100 or 101 => "Audio engine buffer starvation / underrun",
                _ => $"Audio engine dropout (ETW event {eventId})",
            };

        if (label.Length > 140) label = label[..137] + "...";

        string proc = !string.IsNullOrWhiteSpace(processName)
            ? $"{processName} (PID {processId})"
            : processId > 0 ? $"PID {processId}" : "";

        return string.IsNullOrEmpty(proc)
            ? $"{label} [ETW #{eventId}]"
            : $"{label} — {proc} [ETW #{eventId}]";
    }

    [GeneratedRegex(@"\{0\.0\.[01]\.00000000\}\.\{[0-9a-fA-F\-]{36}\}", RegexOptions.CultureInvariant)]
    private static partial Regex EndpointIdRegex();
}

/// <summary>
/// Real-time ETW consumer for <c>Microsoft-Windows-Audio</c> audio engine glitches/dropouts (same provider WPA uses).
/// Requires administrator privileges (<c>AdminOnly.IsRequired</c>). Uses native Win32 <c>advapi32.dll</c> + <c>tdh.dll</c>
/// with zero external dependencies and guarantees cleanup of its ETW session on Stop/Dispose.
/// </summary>
public sealed class AudioGlitchMonitor : IAudioGlitchMonitor
{
    private const string SessionName = "AudioDeviceDebugger-GlitchMonitor";
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EventTraceControlStop = 1;
    private const uint EventControlCodeEnableProvider = 1;
    private const byte TraceLevelInformation = 4;
    private const uint ErrorSuccess = 0;
    private const uint ErrorAlreadyExists = 183;
    private const uint ErrorAccessDenied = 5;
    private const ulong InvalidTraceHandle = unchecked((ulong)-1);

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, string?> _processNames = new();
    private readonly ConcurrentDictionary<(ushort EventId, byte Version), (string? TaskName, string? EventMessage)> _metadataCache = new();

    private ulong _sessionHandle;
    private ulong _traceHandle = InvalidTraceHandle;
    private Thread? _consumerThread;
    private EventRecordCallback? _callbackKeepAlive;
    private int _totalGlitches;
    private volatile bool _running;
    private bool _disposed;

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    public int TotalGlitches => Volatile.Read(ref _totalGlitches);

    public IReadOnlyDictionary<string, int> CountsByTarget => new Dictionary<string, int>(_counts, StringComparer.OrdinalIgnoreCase);

    public event EventHandler<AudioGlitchEvent>? GlitchDetected;
    public event EventHandler<string>? ErrorOccurred;

    public void ResetCounts()
    {
        _counts.Clear();
        Interlocked.Exchange(ref _totalGlitches, 0);
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AudioGlitchMonitor));
            if (_running) return;

            StopStaleSession();

            IntPtr propsPtr = AllocateTraceProperties(out uint bufferSize);
            try
            {
                uint status = StartTraceW(out _sessionHandle, SessionName, propsPtr);
                if (status == ErrorAlreadyExists)
                {
                    StopStaleSession();
                    Marshal.FreeHGlobal(propsPtr);
                    propsPtr = AllocateTraceProperties(out bufferSize);
                    status = StartTraceW(out _sessionHandle, SessionName, propsPtr);
                }
                if (status == ErrorAccessDenied)
                {
                    throw new UnauthorizedAccessException("ETW real-time glitch monitoring requires administrator rights.");
                }
                if (status != ErrorSuccess)
                {
                    throw new InvalidOperationException($"StartTrace failed with Win32 error {status}.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }

            Guid provider = AudioGlitchClassifier.MicrosoftWindowsAudioProvider;
            uint enableStatus = EnableTraceEx2(
                _sessionHandle,
                ref provider,
                EventControlCodeEnableProvider,
                TraceLevelInformation,
                ulong.MaxValue,
                0,
                0,
                IntPtr.Zero);
            if (enableStatus != ErrorSuccess)
            {
                StopSessionLocked();
                throw new InvalidOperationException($"EnableTraceEx2 failed with Win32 error {enableStatus}.");
            }

            _callbackKeepAlive = OnEventRecord;
            var logfile = new EventTraceLogfileW
            {
                LoggerName = SessionName,
                ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                EventRecordCallback = _callbackKeepAlive,
            };

            _traceHandle = OpenTraceW(ref logfile);
            if (_traceHandle == InvalidTraceHandle)
            {
                int err = Marshal.GetLastWin32Error();
                StopSessionLocked();
                throw new InvalidOperationException($"OpenTrace failed with Win32 error {err}.");
            }

            _running = true;
            ulong handleForThread = _traceHandle;
            _consumerThread = new Thread(() => ConsumeLoop(handleForThread))
            {
                IsBackground = true,
                Name = "AudioGlitchMonitor-ETW",
            };
            _consumerThread.Start();
        }
    }

    public void Stop()
    {
        Thread? threadToJoin;
        lock (_gate)
        {
            if (!_running && _sessionHandle == 0 && _traceHandle == InvalidTraceHandle) return;
            _running = false;
            StopSessionLocked();
            threadToJoin = _consumerThread;
            _consumerThread = null;
        }
        if (threadToJoin is not null && Thread.CurrentThread != threadToJoin)
        {
            threadToJoin.Join(2000);
        }
        _processNames.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    private void ConsumeLoop(ulong traceHandle)
    {
        try
        {
            ulong[] handles = [traceHandle];
            uint status = ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
            if (status != ErrorSuccess && IsRunning)
            {
                ErrorOccurred?.Invoke(this, $"ETW glitch monitor stopped (Win32 error {status}).");
            }
        }
        catch (Exception ex)
        {
            if (IsRunning) ErrorOccurred?.Invoke(this, $"ETW glitch monitor error: {ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                if (_traceHandle == traceHandle)
                {
                    CloseTrace(traceHandle);
                    _traceHandle = InvalidTraceHandle;
                }
                _running = false;
            }
        }
    }

    private void OnEventRecord(ref EventRecord record)
    {
        try
        {
            if (!_running) return;
            if (record.EventHeader.ProviderId != AudioGlitchClassifier.MicrosoftWindowsAudioProvider) return;

            ushort eventId = record.EventHeader.EventDescriptor.Id;
            byte version = record.EventHeader.EventDescriptor.Version;
            var key = (eventId, version);
            if (!_metadataCache.TryGetValue(key, out var meta))
            {
                TryReadMetadata(ref record, out string? tName, out string? eMsg);
                meta = (tName, eMsg);
                _metadataCache.TryAdd(key, meta);
            }

            if (!AudioGlitchClassifier.IsGlitchEvent(eventId, meta.TaskName, meta.EventMessage)) return;

            int pid = unchecked((int)record.EventHeader.ProcessId);
            string? procName = ResolveProcessName(pid);
            string? deviceId = ExtractEndpointIdFromRecord(ref record)
                ?? AudioGlitchClassifier.ExtractEndpointId(meta.EventMessage);
            DateTimeOffset timestamp = record.EventHeader.TimeStamp > 0
                ? DateTimeOffset.FromFileTime(record.EventHeader.TimeStamp)
                : DateTimeOffset.Now;

            string description = AudioGlitchClassifier.FormatDescription(eventId, meta.TaskName, meta.EventMessage, pid, procName);

            Interlocked.Increment(ref _totalGlitches);
            string targetKey = deviceId ?? procName ?? $"PID {pid}";
            _counts.AddOrUpdate(targetKey, 1, (_, c) => c + 1);

            GlitchDetected?.Invoke(this, new AudioGlitchEvent(timestamp, eventId, pid, procName, deviceId, description));
        }
        catch
        {
            // Never let managed exceptions unwind across the native advapi32!ProcessTrace callback boundary.
        }
    }

    private static unsafe string? ExtractEndpointIdFromRecord(ref EventRecord record)
    {
        if (record.UserData == IntPtr.Zero || record.UserDataLength < 110 || record.UserDataLength > 32768)
        {
            return null;
        }
        var span = new ReadOnlySpan<byte>((void*)record.UserData, record.UserDataLength);
        return AudioGlitchClassifier.ExtractEndpointIdFromUserData(span);
    }

    private string? ResolveProcessName(int pid)
    {
        if (pid <= 0) return null;
        return _processNames.GetOrAdd(pid, static id =>
        {
            try
            {
                using var p = Process.GetProcessById(id);
                return p.ProcessName;
            }
            catch
            {
                return null;
            }
        });
    }

    private static void TryReadMetadata(ref EventRecord record, out string? taskName, out string? eventMessage)
    {
        taskName = null;
        eventMessage = null;
        uint bufferSize = 0;
        uint status = TdhGetEventInformation(ref record, 0, IntPtr.Zero, IntPtr.Zero, ref bufferSize);
        if (status != 122 || bufferSize == 0 || bufferSize > 65536) return; // 122 = ERROR_INSUFFICIENT_BUFFER

        IntPtr buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            status = TdhGetEventInformation(ref record, 0, IntPtr.Zero, buffer, ref bufferSize);
            if (status != ErrorSuccess) return;

            var info = Marshal.PtrToStructure<TraceEventInfoHeader>(buffer);
            if (info.TaskNameOffset > 0 && info.TaskNameOffset < bufferSize)
                taskName = Marshal.PtrToStringUni(buffer + (int)info.TaskNameOffset);
            if (info.EventMessageOffset > 0 && info.EventMessageOffset < bufferSize)
                eventMessage = Marshal.PtrToStringUni(buffer + (int)info.EventMessageOffset);
        }
        catch
        {
            // Manifest lookup is best-effort.
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void StopSessionLocked()
    {
        if (_sessionHandle != 0)
        {
            IntPtr props = AllocateTraceProperties(out _);
            try { ControlTraceW(_sessionHandle, SessionName, props, EventTraceControlStop); }
            finally { Marshal.FreeHGlobal(props); }
            _sessionHandle = 0;
        }
        if (_traceHandle != InvalidTraceHandle)
        {
            CloseTrace(_traceHandle);
            _traceHandle = InvalidTraceHandle;
        }
    }

    private static void StopStaleSession()
    {
        IntPtr props = AllocateTraceProperties(out _);
        try { ControlTraceW(0, SessionName, props, EventTraceControlStop); }
        finally { Marshal.FreeHGlobal(props); }
    }

    private static IntPtr AllocateTraceProperties(out uint bufferSize)
    {
        int structSize = Marshal.SizeOf<EventTraceProperties>();
        int nameBytes = (SessionName.Length + 1) * 2;
        bufferSize = (uint)(structSize + nameBytes + 64);
        IntPtr ptr = Marshal.AllocHGlobal((int)bufferSize);
        Marshal.Copy(new byte[bufferSize], 0, ptr, (int)bufferSize);
        var props = new EventTraceProperties
        {
            Wnode = new WnodeHeader
            {
                BufferSize = bufferSize,
                Flags = WnodeFlagTracedGuid,
                ClientContext = 1, // QPC
            },
            BufferSize = 64,
            MinimumBuffers = 4,
            MaximumBuffers = 16,
            LogFileMode = EventTraceRealTimeMode,
            FlushTimer = 1,
            LoggerNameOffset = (uint)structSize,
        };
        Marshal.StructureToPtr(props, ptr, false);
        return ptr;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallback(ref EventRecord eventRecord);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong sessionHandle, string sessionName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(
        ulong traceHandle,
        ref Guid providerId,
        uint controlCode,
        byte level,
        ulong matchAnyKeyword,
        ulong matchAllKeyword,
        uint timeout,
        IntPtr enableParameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong OpenTraceW(ref EventTraceLogfileW logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong traceHandle);

    [DllImport("tdh.dll")]
    private static extern uint TdhGetEventInformation(ref EventRecord pEvent, uint tdhContextCount, IntPtr pTdhContext, IntPtr pBuffer, ref uint pBufferSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventDescriptor
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHeader
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EventDescriptor EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EtwBufferContext
    {
        public byte ProcessorNumber;
        public byte Alignment;
        public ushort LoggerId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventRecord
    {
        public EventHeader EventHeader;
        public EtwBufferContext BufferContext;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeader
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public TimeZoneInfoNative TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeZoneInfoNative
    {
        public int Bias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public ushort[] StandardName;
        public SystemTimeNative StandardDate;
        public int StandardBias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public ushort[] DaylightName;
        public SystemTimeNative DaylightDate;
        public int DaylightBias;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTimeNative
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EventTraceLogfileW
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? LogFileName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EventTraceNative CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public EventRecordCallback? EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceNative
    {
        public EventTraceHeaderNative Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceHeaderNative
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public uint KernelTime;
        public uint UserTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceEventInfoHeader
    {
        public Guid ProviderGuid;
        public Guid EventGuid;
        public EventDescriptor EventDescriptor;
        public uint DecodingSource;
        public uint ProviderNameOffset;
        public uint LevelNameOffset;
        public uint ChannelNameOffset;
        public uint KeywordsNameOffset;
        public uint TaskNameOffset;
        public uint OpcodeNameOffset;
        public uint EventMessageOffset;
    }
}
