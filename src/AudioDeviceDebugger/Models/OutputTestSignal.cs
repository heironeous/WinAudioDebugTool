namespace AudioDeviceDebugger.Models;

/// <summary>Selectable output test signal for full-output and per-channel speaker tests.</summary>
public enum OutputTestSignal
{
    Music,
    Sine1kHz,
    FrequencySweep,
    PinkNoise,
    StereoPolarity,
    SpokenChannelLabels,
}

public static class OutputTestSignalText
{
    public static readonly IReadOnlyList<OutputTestSignal> All =
    [
        OutputTestSignal.Music,
        OutputTestSignal.Sine1kHz,
        OutputTestSignal.FrequencySweep,
        OutputTestSignal.PinkNoise,
        OutputTestSignal.StereoPolarity,
        OutputTestSignal.SpokenChannelLabels,
    ];

    public static string Name(OutputTestSignal signal) => signal switch
    {
        OutputTestSignal.Music => "Test music",
        OutputTestSignal.Sine1kHz => "1 kHz sine",
        OutputTestSignal.FrequencySweep => "Sweep (20 Hz–20 kHz)",
        OutputTestSignal.PinkNoise => "Pink noise",
        OutputTestSignal.StereoPolarity => "Polarity / phase",
        OutputTestSignal.SpokenChannelLabels => "Spoken L / R labels",
        _ => signal.ToString(),
    };

    public static string Description(OutputTestSignal signal) => signal switch
    {
        OutputTestSignal.Music => "Short generated music clip (drums, bass, chords, melody)",
        OutputTestSignal.Sine1kHz => "Pure 1 kHz reference sine wave at −12 dBFS (3 s)",
        OutputTestSignal.FrequencySweep => "Logarithmic frequency sweep from 20 Hz to 20 kHz (5 s)",
        OutputTestSignal.PinkNoise => "Equal-energy-per-octave pink noise (−3 dB/oct) for speaker & room checks (4 s)",
        OutputTestSignal.StereoPolarity => "Alternates in-phase (centered) and out-of-phase (inverted R) tones to check speaker wiring",
        OutputTestSignal.SpokenChannelLabels => "Speaks each channel's name ('Left', 'Right', …) one speaker at a time",
        _ => "",
    };
}
