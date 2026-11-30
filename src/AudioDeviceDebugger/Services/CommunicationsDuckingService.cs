using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

/// <summary>What Windows does to other sounds while a call is running ("When Windows detects communications activity"
/// on the Sound control panel's Communications tab). The values are the registry's.</summary>
public enum DuckingPreference
{
    MuteOthers = 0,
    ReduceBy80 = 1,
    ReduceBy50 = 2,
    DoNothing = 3,
}

public interface ICommunicationsDuckingService
{
    DuckingPreference Get();
    void Set(DuckingPreference preference);
}

/// <summary>
/// Reads and writes the current user's communications ducking preference: the DWORD <c>UserDuckingPreference</c> under
/// <c>HKCU\Software\Microsoft\Multimedia\Audio</c>, the value the Communications tab writes. No value means Windows'
/// default, "reduce the volume of other sounds by 80%". Per user, so no administrator rights are needed.
/// </summary>
public sealed class CommunicationsDuckingService : ICommunicationsDuckingService
{
    internal const string KeyPath = @"Software\Microsoft\Multimedia\Audio";
    internal const string ValueName = "UserDuckingPreference";

    public DuckingPreference Get()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return FromRegistry(key?.GetValue(ValueName));
    }

    public void Set(DuckingPreference preference)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        key.SetValue(ValueName, (int)preference, RegistryValueKind.DWord);
    }

    /// <summary>The stored value, or Windows' default for a missing or unknown one.</summary>
    internal static DuckingPreference FromRegistry(object? value) =>
        value is int i && Enum.IsDefined(typeof(DuckingPreference), i) ? (DuckingPreference)i : DuckingPreference.ReduceBy80;

    /// <summary>The choices in the Communications tab's order, with its wording.</summary>
    public static IReadOnlyList<DuckingPreference> All { get; } =
        [DuckingPreference.MuteOthers, DuckingPreference.ReduceBy80, DuckingPreference.ReduceBy50, DuckingPreference.DoNothing];

    public static string Label(DuckingPreference preference) => preference switch
    {
        DuckingPreference.MuteOthers => "Mute all other sounds",
        DuckingPreference.ReduceBy80 => "Reduce the volume of other sounds by 80%",
        DuckingPreference.ReduceBy50 => "Reduce the volume of other sounds by 50%",
        _ => "Do nothing",
    };
}
