using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace AudioDeviceDebugger.Interop;

/// <summary>
/// Reads single endpoint properties with a direct <c>IPropertyStore::GetValue(key)</c>.
/// </summary>
/// <remarks>
/// NAudio's <c>MMDevice.FriendlyName</c> (and <c>PropertyStore[key]</c>) find a key by walking every entry with
/// <c>GetAt</c> — and FriendlyName walks it twice (Contains + indexer). Endpoint stores hold ~150 entries and each
/// <c>GetAt</c> costs ~0.5 ms, so one name took up to ~450 ms and enumerating ~30 endpoints took ~4 s. A direct
/// keyed lookup is ~0–1 ms. Not thread-safe; create one per thread.
/// </remarks>
internal sealed class EndpointPropertyReader : IDisposable
{
    private const int StgmRead = 0;
    private const ushort VtLpwstr = 31;
    private const ushort VtUi4 = 19;
    private const ushort VtBool = 11;
    private const ushort VtClsid = 72;
    private const ushort VtBlob = 65;

    private IMMDeviceEnumeratorRaw? _enumerator = CoreAudioNative.CreateEnumerator();

    public string? TryGetString(string deviceId, PropertyKey key) =>
        Read(deviceId, key, value => value.vt == VtLpwstr ? Marshal.PtrToStringUni(value.pointerValue) : null);

    public uint? TryGetUInt32(string deviceId, PropertyKey key) =>
        Read<uint?>(deviceId, key, value => value.vt == VtUi4 ? (uint)(value.pointerValue.ToInt64() & 0xFFFFFFFF) : null);

    /// <summary>VT_CLSID: a pointer to the GUID.</summary>
    public Guid? TryGetGuid(string deviceId, PropertyKey key) =>
        Read<Guid?>(deviceId, key, value =>
            value.vt == VtClsid && value.pointerValue != IntPtr.Zero ? Marshal.PtrToStructure<Guid>(value.pointerValue) : null);

    /// <summary>VT_BLOB: a ULONG size, then (8-byte aligned) the pointer to the bytes.</summary>
    public byte[]? TryGetBlob(string deviceId, PropertyKey key) =>
        Read(deviceId, key, value =>
        {
            if (value.vt != VtBlob || value.padding == IntPtr.Zero) return null;
            var bytes = new byte[(int)(value.pointerValue.ToInt64() & 0xFFFFFFFF)];
            Marshal.Copy(value.padding, bytes, 0, bytes.Length);
            return bytes;
        });

    /// <summary>VT_BOOL: a VARIANT_BOOL (0 or -1) in the low 16 bits of the value.</summary>
    public bool? TryGetBool(string deviceId, PropertyKey key) =>
        Read<bool?>(deviceId, key, value => value.vt == VtBool ? (value.pointerValue.ToInt64() & 0xFFFF) != 0 : null);

    private T? Read<T>(string deviceId, PropertyKey key, Func<RawPropVariant, T?> convert)
    {
        if (_enumerator is null) return default;

        IMMDeviceRaw? device = null;
        IPropertyStoreRaw? store = null;
        try
        {
            if (_enumerator.GetDevice(deviceId, out device) != 0 || device is null) return default;
            if (device.OpenPropertyStore(StgmRead, out store) != 0 || store is null) return default;
            if (store.GetValue(ref key, out var value) != 0) return default;
            try
            {
                return convert(value);
            }
            finally
            {
                CoreAudioNative.PropVariantClear(ref value);
            }
        }
        catch
        {
            return default;
        }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
            if (device is not null) Marshal.ReleaseComObject(device);
        }
    }

    public void Dispose()
    {
        // Never ReleaseComObject on _enumerator (shared CLSID_MMDeviceEnumerator singleton).
        _enumerator = null;
    }
}
