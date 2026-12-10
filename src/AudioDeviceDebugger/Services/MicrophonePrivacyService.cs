using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

/// <summary>Windows Microphone privacy status from CapabilityAccessManager\ConsentStore\microphone.</summary>
public sealed record MicPrivacyStatus(
    bool MasterAllowed,
    bool DesktopAppsAllowed,
    string MasterRaw,
    string NonPackagedRaw,
    string Summary)
{
    public bool IsAllowedForDesktopApps => MasterAllowed && DesktopAppsAllowed;
}

/// <summary>Reads Windows Microphone privacy settings to detect when Windows blocks desktop apps from using mics.</summary>
public static class MicrophonePrivacyService
{
    private const string MicConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    private const string NonPackagedSubKey = MicConsentKey + @"\NonPackaged";

    public static MicPrivacyStatus Read()
    {
        string? master = ReadValue(Registry.CurrentUser, MicConsentKey)
            ?? ReadValue(Registry.LocalMachine, MicConsentKey);
        string? nonPackaged = ReadValue(Registry.CurrentUser, NonPackagedSubKey)
            ?? ReadValue(Registry.LocalMachine, NonPackagedSubKey);
        return Evaluate(master, nonPackaged);
    }

    public static MicPrivacyStatus Evaluate(string? masterValue, string? nonPackagedValue)
    {
        bool masterOk = !string.Equals(masterValue, "Deny", StringComparison.OrdinalIgnoreCase);
        bool desktopOk = !string.Equals(nonPackagedValue, "Deny", StringComparison.OrdinalIgnoreCase);

        string summary = (!masterOk, !desktopOk) switch
        {
            (true, _) => "Windows Microphone access is turned OFF in Privacy & security settings.",
            (false, true) => "Windows blocks desktop apps from accessing the microphone (NonPackaged = Deny).",
            _ => "Windows Microphone privacy allows desktop apps.",
        };

        return new MicPrivacyStatus(
            MasterAllowed: masterOk,
            DesktopAppsAllowed: desktopOk,
            MasterRaw: masterValue ?? "Allow (default)",
            NonPackagedRaw: nonPackagedValue ?? "Allow (default)",
            Summary: summary);
    }

    private static string? ReadValue(RegistryKey hive, string path)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue("Value") as string;
        }
        catch
        {
            return null;
        }
    }
}
