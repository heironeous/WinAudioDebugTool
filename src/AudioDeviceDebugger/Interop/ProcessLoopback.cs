using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace AudioDeviceDebugger.Interop;

/// <summary>Process loopback mode for Windows 10 2004+ (build 19041+) per-app capture.</summary>
public enum ProcessLoopbackMode
{
    IncludeTargetProcessTree = 0,
    ExcludeTargetProcessTree = 1,
}

/// <summary>
/// Captures audio rendered by a single process tree (Windows 10 2004+ / build 19041+) using
/// <c>ActivateAudioInterfaceAsync("VAD\Process_Loopback", ...)</c> and WASAPI loopback.
/// Runs on its own MTA thread and delivers 48 kHz stereo 32-bit IEEE float buffers.
/// </summary>
public sealed class ProcessLoopbackCapture : IDisposable
{
    private const string VirtualAudioDeviceProcessLoopback = @"VAD\Process_Loopback";
    private const int AudioClientActivationTypeProcessLoopback = 1;
    private const int ShareModeShared = 0;
    private const int StreamFlagsLoopback = 0x00020000;
    private const uint BufferSilentFlag = 0x2;
    private const uint BufferDiscontinuityFlag = 0x1;
    private const long BufferDuration100Ns = 2_000_000; // 200 ms
    private const ushort VtBlob = 65;

    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid IidAudioCaptureClient = typeof(IAudioCaptureClientNative).GUID;

    private readonly uint _targetProcessId;
    private readonly ProcessLoopbackMode _mode;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;
    private int _disposed;

    public ProcessLoopbackCapture(int targetProcessId, ProcessLoopbackMode mode = ProcessLoopbackMode.IncludeTargetProcessTree, int sampleRate = 48000, int channels = 2)
    {
        if (targetProcessId <= 0) throw new ArgumentOutOfRangeException(nameof(targetProcessId));
        _targetProcessId = (uint)targetProcessId;
        _mode = mode;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>True on Windows 10 build 19041 (2004) or later, where process loopback is supported.</summary>
    public static bool IsSupportedOnCurrentOs =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    /// <summary>Raised on the capture thread with raw PCM bytes in <see cref="WaveFormat"/>.</summary>
    public event Action<byte[], int>? DataAvailable;

    /// <summary>Raised when the capture stops (with an exception if an error occurred).</summary>
    public event Action<Exception?>? Stopped;

    public int DiscontinuityCount { get; private set; }

    public void Start()
    {
        if (!IsSupportedOnCurrentOs)
        {
            throw new PlatformNotSupportedException("Per-app loopback capture requires Windows 10 2004 (build 19041) or later.");
        }
        if (_thread is not null) throw new InvalidOperationException("Capture already started.");

        using var ready = new ManualResetEventSlim(false);
        Exception? startError = null;

        _thread = new Thread(() => RunLoop(ready, ref startError))
        {
            IsBackground = true,
            Name = $"ProcessLoopback-{_targetProcessId}",
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();

        ready.Wait();
        if (startError is not null)
        {
            _thread.Join(1000);
            throw startError;
        }
    }

    public bool Stop()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { /* already disposed */ }
        if (_thread is not null && Thread.CurrentThread != _thread)
        {
            return _thread.Join(2000);
        }
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        bool joined = Stop();
        if (joined) _cts.Dispose();
    }

    private void RunLoop(ManualResetEventSlim ready, ref Exception? startError)
    {
        IAudioClientRaw? client = null;
        IAudioCaptureClientNative? capture = null;
        IntPtr formatPtr = IntPtr.Zero;
        Exception? exitError = null;
        bool signaled = false;

        try
        {
            client = ActivateProcessLoopbackClient(_targetProcessId, _mode);

            formatPtr = MarshalWaveFormat(WaveFormat);
            Marshal.ThrowExceptionForHR(client.Initialize(
                ShareModeShared,
                StreamFlagsLoopback,
                BufferDuration100Ns,
                0,
                formatPtr,
                IntPtr.Zero));

            var captureIid = IidAudioCaptureClient;
            Marshal.ThrowExceptionForHR(client.GetService(ref captureIid, out object service));
            capture = (IAudioCaptureClientNative)service;

            Marshal.ThrowExceptionForHR(client.Start());

            ready.Set();
            signaled = true;

            int bytesPerFrame = WaveFormat.BlockAlign;
            byte[] buffer = new byte[WaveFormat.AverageBytesPerSecond / 10]; // 100 ms scratch

            while (!_cts.IsCancellationRequested)
            {
                Drain(capture, bytesPerFrame, ref buffer);
                _cts.Token.WaitHandle.WaitOne(10);
            }

            try { client.Stop(); } catch { /* shutting down */ }
            try { Drain(capture, bytesPerFrame, ref buffer); } catch { /* shutting down */ }
        }
        catch (Exception ex)
        {
            if (!signaled)
            {
                startError = ex;
                ready.Set();
                signaled = true;
            }
            else
            {
                exitError = ex;
            }
        }
        finally
        {
            if (!signaled) ready.Set();
            if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
            if (capture is not null && Marshal.IsComObject(capture)) Marshal.ReleaseComObject(capture);
            if (client is not null && Marshal.IsComObject(client)) Marshal.ReleaseComObject(client);
            if (startError is null) Stopped?.Invoke(exitError);
        }
    }

    private void Drain(IAudioCaptureClientNative capture, int bytesPerFrame, ref byte[] buffer)
    {
        while (true)
        {
            int hr = capture.GetNextPacketSize(out uint packetFrames);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (packetFrames == 0) break;

            hr = capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);

            int byteCount = checked((int)frames * bytesPerFrame);
            try
            {
                if ((flags & BufferDiscontinuityFlag) != 0) DiscontinuityCount++;

                if (buffer.Length < byteCount) buffer = new byte[byteCount];
                if ((flags & BufferSilentFlag) != 0 || data == IntPtr.Zero)
                {
                    Array.Clear(buffer, 0, byteCount);
                }
                else
                {
                    Marshal.Copy(data, buffer, 0, byteCount);
                }
            }
            finally
            {
                capture.ReleaseBuffer(frames);
            }

            if (byteCount > 0)
            {
                DataAvailable?.Invoke(buffer, byteCount);
            }
        }
    }

    private static IAudioClientRaw ActivateProcessLoopbackClient(uint targetProcessId, ProcessLoopbackMode mode)
    {
        var activationParams = new AudioClientActivationParams
        {
            ActivationType = AudioClientActivationTypeProcessLoopback,
            ProcessLoopbackParams = new AudioClientProcessLoopbackParams
            {
                TargetProcessId = targetProcessId,
                ProcessLoopbackMode = (int)mode,
            },
        };

        int blobSize = Marshal.SizeOf<AudioClientActivationParams>();
        IntPtr blobPtr = Marshal.AllocCoTaskMem(blobSize);
        IntPtr propVarPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<PropVariantBlob>());
        try
        {
            Marshal.StructureToPtr(activationParams, blobPtr, false);
            var propVar = new PropVariantBlob
            {
                Vt = VtBlob,
                BlobSize = (uint)blobSize,
                BlobData = blobPtr,
            };
            Marshal.StructureToPtr(propVar, propVarPtr, false);

            var handler = new CompletionHandler();
            var iid = IidAudioClient;
            int hr = ActivateAudioInterfaceAsync(
                VirtualAudioDeviceProcessLoopback,
                ref iid,
                propVarPtr,
                handler,
                out IntPtr asyncOp);
            Marshal.ThrowExceptionForHR(hr);
            if (asyncOp != IntPtr.Zero) Marshal.Release(asyncOp);

            return handler.WaitForClient(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Marshal.FreeCoTaskMem(propVarPtr);
            Marshal.FreeCoTaskMem(blobPtr);
        }
    }

    private static IntPtr MarshalWaveFormat(WaveFormat format)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        format.Serialize(bw);
        byte[] all = ms.ToArray();
        // NAudio WaveFormat.Serialize prepends a 4-byte length prefix (lesson 12).
        int payloadLength = all.Length - 4;
        IntPtr ptr = Marshal.AllocCoTaskMem(payloadLength);
        Marshal.Copy(all, 4, ptr, payloadLength);
        return ptr;
    }

    [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IntPtr activationOperation);

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProcessLoopbackParams
    {
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public int ActivationType;
        public AudioClientProcessLoopbackParams ProcessLoopbackParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariantBlob
    {
        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public uint BlobSize;
        public IntPtr BlobData;
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject { }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig] int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClientRaw
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    private sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        private readonly TaskCompletionSource<(int Hr, object? Obj)> _tcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _abandoned;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            try
            {
                int hr = activateOperation.GetActivateResult(out int activateHr, out object? obj);
                int finalHr = hr < 0 ? hr : activateHr;
                if (Volatile.Read(ref _abandoned) != 0)
                {
                    if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
                    return 0;
                }
                if (!_tcs.TrySetResult((finalHr, obj)) && obj is not null && Marshal.IsComObject(obj))
                {
                    Marshal.ReleaseComObject(obj);
                }
            }
            catch (Exception ex)
            {
                _tcs.TrySetResult((ex.HResult, null));
            }
            return 0;
        }

        public IAudioClientRaw WaitForClient(TimeSpan timeout)
        {
            if (!_tcs.Task.Wait(timeout))
            {
                Interlocked.Exchange(ref _abandoned, 1);
                if (_tcs.Task.IsCompletedSuccessfully)
                {
                    var (_, lateObj) = _tcs.Task.Result;
                    if (lateObj is not null && Marshal.IsComObject(lateObj)) Marshal.ReleaseComObject(lateObj);
                }
                throw new TimeoutException("Timed out activating Windows process loopback.");
            }

            var (hr, activated) = _tcs.Task.Result;
            if (hr < 0)
            {
                if (activated is not null && Marshal.IsComObject(activated)) Marshal.ReleaseComObject(activated);
                Marshal.ThrowExceptionForHR(hr);
            }
            if (activated is not IAudioClientRaw client)
            {
                if (activated is not null && Marshal.IsComObject(activated)) Marshal.ReleaseComObject(activated);
                throw new InvalidOperationException("Windows did not return an IAudioClient for process loopback.");
            }
            return client;
        }
    }
}
