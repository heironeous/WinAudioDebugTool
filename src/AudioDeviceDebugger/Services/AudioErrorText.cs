namespace AudioDeviceDebugger.Services;

/// <summary>Readable reasons for the WASAPI errors a stream runs into when its device goes away or is reset —
/// NAudio passes them on as bare COMExceptions ("Exception from HRESULT: 0x88890004").</summary>
public static class AudioErrorText
{
    internal const int DeviceInvalidated = unchecked((int)0x88890004);       // AUDCLNT_E_DEVICE_INVALIDATED
    internal const int UnsupportedFormat = unchecked((int)0x88890008);       // AUDCLNT_E_UNSUPPORTED_FORMAT
    internal const int ServiceNotRunning = unchecked((int)0x88890010);       // AUDCLNT_E_SERVICE_NOT_RUNNING
    internal const int ResourcesInvalidated = unchecked((int)0x88890026);    // AUDCLNT_E_RESOURCES_INVALIDATED
    internal const int DeviceInUse = unchecked((int)0x8889000A);             // AUDCLNT_E_DEVICE_IN_USE
    internal const int ExclusiveNotAllowed = unchecked((int)0x8889000E);     // AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED
    internal const int BufferSizeNotAligned = unchecked((int)0x88890019);    // AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED
    internal const int RawModeUnsupported = unchecked((int)0x88890027);      // AUDCLNT_E_RAW_MODE_UNSUPPORTED
    internal const int NotFound = unchecked((int)0x80070490);                // E_NOTFOUND (endpoint no longer exists)
    internal const int AccessDenied = unchecked((int)0x80070005);            // E_ACCESSDENIED (e.g. mic privacy blocked)

    /// <summary>A short reason for <paramref name="error"/>: a plain-words text for the known stream errors,
    /// otherwise the exception's own message.</summary>
    public static string Describe(Exception error) => error.HResult switch
    {
        DeviceInvalidated => "the device was disconnected or removed (AUDCLNT_E_DEVICE_INVALIDATED)",
        UnsupportedFormat => "the driver rejected this format (AUDCLNT_E_UNSUPPORTED_FORMAT)",
        ResourcesInvalidated => "the device's audio stream was reset (AUDCLNT_E_RESOURCES_INVALIDATED)",
        ServiceNotRunning => "the Windows audio service isn't running (AUDCLNT_E_SERVICE_NOT_RUNNING)",
        DeviceInUse => "another app is using the device in exclusive mode (AUDCLNT_E_DEVICE_IN_USE)",
        ExclusiveNotAllowed => "exclusive mode is disabled for this device (AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED)",
        BufferSizeNotAligned => "the driver requires an aligned exclusive buffer period (AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED)",
        RawModeUnsupported => "the driver does not support raw (unprocessed) mode on this endpoint (AUDCLNT_E_RAW_MODE_UNSUPPORTED)",
        NotFound => "the device no longer exists (E_NOTFOUND)",
        AccessDenied => "access was denied — check Windows microphone privacy settings (E_ACCESSDENIED)",
        _ => error.Message,
    };
}

/// <summary>A test's output stopped by itself before the sound had finished playing: the stream reported an error
/// (e.g. the Bluetooth headset dropped), or it stopped taking audio altogether.</summary>
public sealed class PlaybackFailedException(string outputName, TimeSpan elapsed, Exception? error)
    : Exception(error is null
        ? $"playback on \"{outputName}\" stopped responding after {elapsed.TotalSeconds:0.0} s"
        : $"playback on \"{outputName}\" stopped after {elapsed.TotalSeconds:0.0} s: {AudioErrorText.Describe(error)}", error);
