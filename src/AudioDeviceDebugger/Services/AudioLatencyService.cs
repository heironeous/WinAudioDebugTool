using System.Runtime.InteropServices;
using AudioDeviceDebugger.Interop;
using AudioDeviceDebugger.Models;

namespace AudioDeviceDebugger.Services;

/// <summary>WASAPI engine period, buffer-limit, and stream-latency metrics for an active audio endpoint.</summary>
public sealed record WasapiLatencyMetrics(
    int SampleRate,
    double DefaultPeriodMs,
    double MinimumPeriodMs,
    double? BufferMinMs,
    double? BufferMaxMs,
    double? StreamLatencyMs,
    uint? EngineDefaultPeriodFrames,
    uint? EngineFundamentalPeriodFrames,
    uint? EngineMinPeriodFrames,
    uint? EngineMaxPeriodFrames,
    uint? EngineCurrentPeriodFrames);

/// <summary>Pure formatting helpers for <see cref="WasapiLatencyMetrics"/>.</summary>
public static class WasapiLatencyFormat
{
    public static double TicksToMs(long hns) => hns / 10_000.0;

    public static double FramesToMs(uint frames, int sampleRate) =>
        sampleRate > 0 ? frames * 1000.0 / sampleRate : 0.0;

    public static IReadOnlyList<InventoryRow> ToInventoryRows(WasapiLatencyMetrics m)
    {
        var rows = new List<InventoryRow>
        {
            new("Device period",
                $"Default {m.DefaultPeriodMs:0.##} ms · min {m.MinimumPeriodMs:0.##} ms",
                "IAudioClient::GetDevicePeriod — the audio engine's normal processing period and the shortest exclusive-mode period the driver allows."),
        };

        if (m.EngineDefaultPeriodFrames is { } defF && m.EngineMinPeriodFrames is { } minF && m.EngineMaxPeriodFrames is { } maxF)
        {
            double defMs = FramesToMs(defF, m.SampleRate);
            double minMs = FramesToMs(minF, m.SampleRate);
            double maxMs = FramesToMs(maxF, m.SampleRate);
            string fund = m.EngineFundamentalPeriodFrames is { } ff ? $", step {ff} frames" : "";
            rows.Add(new InventoryRow("Low-latency engine (Client3)",
                $"Min {minMs:0.##} ms ({minF} frames) · default {defMs:0.##} ms ({defF}) · max {maxMs:0.##} ms ({maxF})",
                $"IAudioClient3::GetSharedModeEnginePeriod at {m.SampleRate} Hz{fund}. Apps using InitializeSharedAudioStream can request down to the minimum period in shared mode."));
        }

        if (m.EngineCurrentPeriodFrames is { } curF)
        {
            rows.Add(new InventoryRow("Current engine period",
                $"{FramesToMs(curF, m.SampleRate):0.##} ms ({curF} frames)",
                "IAudioClient3::GetCurrentSharedModeEnginePeriod — the period the Windows audio engine is currently running this endpoint at."));
        }

        if (m.BufferMinMs is { } bMin && m.BufferMaxMs is { } bMax)
        {
            rows.Add(new InventoryRow("Buffer limits (event)",
                $"{bMin:0.##} ms – {bMax:0.##} ms",
                "IAudioClient2::GetBufferSizeLimits for an event-driven stream at the endpoint's mix format."));
        }

        if (m.StreamLatencyMs is { } lat)
        {
            rows.Add(new InventoryRow("Stream latency",
                $"{lat:0.##} ms",
                "IAudioClient::GetStreamLatency — maximum delay between passing a sample to the engine and it reaching the hardware (shared mode)."));
        }

        return rows;
    }
}

/// <summary>Queries WASAPI period, buffer limits, and IAudioClient3 low-latency metrics for an active endpoint.</summary>
public static class AudioLatencyService
{
    public static WasapiLatencyMetrics Query(string endpointId, bool isOutput)
    {
        IAudioClient3Native? client3 = null;
        IntPtr mixPtr = IntPtr.Zero;
        IntPtr currentFmtPtr = IntPtr.Zero;

        try
        {
            client3 = AudioClient2Activator.ActivateClient3(endpointId);
            Marshal.ThrowExceptionForHR(client3.GetDevicePeriod(out long defaultPeriod, out long minPeriod));
            Marshal.ThrowExceptionForHR(client3.GetMixFormat(out mixPtr));

            int sampleRate = Marshal.ReadInt32(mixPtr, 4);

            double? bufMinMs = null;
            double? bufMaxMs = null;
            if (client3.GetBufferSizeLimits(mixPtr, eventDriven: 1, out long minDur, out long maxDur) == 0)
            {
                bufMinMs = WasapiLatencyFormat.TicksToMs(minDur);
                bufMaxMs = WasapiLatencyFormat.TicksToMs(maxDur);
            }

            uint? engDef = null, engFund = null, engMin = null, engMax = null, engCur = null;
            if (client3.GetSharedModeEnginePeriod(mixPtr, out uint d, out uint f, out uint mn, out uint mx) == 0)
            {
                engDef = d;
                engFund = f;
                engMin = mn;
                engMax = mx;
            }
            if (client3.GetCurrentSharedModeEnginePeriod(out currentFmtPtr, out uint cur) == 0 && cur > 0)
            {
                engCur = cur;
            }

            // GetStreamLatency requires an initialized stream. Only initialize outputs (unstarted, silent) —
            // never open a Bluetooth/headset mic just to inspect the Driver tab (would trigger call mode).
            double? streamLatencyMs = null;
            if (isOutput && client3.Initialize(0, 0, 0, 0, mixPtr, IntPtr.Zero) == 0
                && client3.GetStreamLatency(out long latTicks) == 0)
            {
                streamLatencyMs = WasapiLatencyFormat.TicksToMs(latTicks);
            }

            return new WasapiLatencyMetrics(
                SampleRate: sampleRate,
                DefaultPeriodMs: WasapiLatencyFormat.TicksToMs(defaultPeriod),
                MinimumPeriodMs: WasapiLatencyFormat.TicksToMs(minPeriod),
                BufferMinMs: bufMinMs,
                BufferMaxMs: bufMaxMs,
                StreamLatencyMs: streamLatencyMs,
                EngineDefaultPeriodFrames: engDef,
                EngineFundamentalPeriodFrames: engFund,
                EngineMinPeriodFrames: engMin,
                EngineMaxPeriodFrames: engMax,
                EngineCurrentPeriodFrames: engCur);
        }
        finally
        {
            if (currentFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(currentFmtPtr);
            if (mixPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixPtr);
            if (client3 is not null) Marshal.ReleaseComObject(client3);
        }
    }
}
