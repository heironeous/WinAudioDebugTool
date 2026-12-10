using AudioDeviceDebugger.Interop;
using Microsoft.Win32;

namespace AudioDeviceDebugger.Services;

/// <summary>Windows Microphone privacy status from Windows Capability Access Manager (with registry fallback).</summary>
public sealed record MicPrivacyStatus(
    bool MasterAllowed,
    bool DesktopAppsAllowed,
    string MasterRaw,
    string NonPackagedRaw,
    string Summary,
    bool RequiresPrompt = false)
{
    public bool IsAllowedForDesktopApps => MasterAllowed && DesktopAppsAllowed && !RequiresPrompt;
}

/// <summary>Reads Windows Microphone privacy settings to detect when Windows blocks desktop apps from using mics.</summary>
public static class MicrophonePrivacyService
{
    private const string MicConsentKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    private const string NonPackagedSubKey = MicConsentKey + @"\NonPackaged";
    private const string AppPrivacyPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";
    private const string MicPolicyValueName = "LetAppsAccessMicrophone";

    public static MicPrivacyStatus Read()
    {
        // Primary check: ask Windows' Capability Access Manager directly (Windows 10 1903+ and Windows 11).
        // On Windows 11, ConsentStore\microphone\Value can be "Deny" (for Store/packaged apps or HKLM defaults)
        // even while desktop apps are allowed, so querying AppCapability avoids false negatives.
        var capabilityStatus = AppCapabilityAccess.TryCheckAccess("microphone");
        if (capabilityStatus is { } status && status != AppCapabilityAccessStatus.NotDeclaredByApp)
        {
            return EvaluateCapability(status);
        }

        // Fallback for older Windows 10 builds or environments where WinRT AppCapability is unavailable.
        // Do not fall back to HKLM\...\ConsentStore\microphone, which defaults to "Deny" on Windows 11.
        int? policy = ReadDword(Registry.LocalMachine, AppPrivacyPolicyKey, MicPolicyValueName);
        string? master = ReadValue(Registry.CurrentUser, MicConsentKey);
        string? nonPackaged = ReadValue(Registry.CurrentUser, NonPackagedSubKey);
        return Evaluate(master, nonPackaged, policy);
    }

    public static MicPrivacyStatus EvaluateCapability(AppCapabilityAccessStatus status) => status switch
    {
        AppCapabilityAccessStatus.Allowed => new MicPrivacyStatus(
            MasterAllowed: true,
            DesktopAppsAllowed: true,
            MasterRaw: "Allowed (AppCapability)",
            NonPackagedRaw: "Allowed (AppCapability)",
            Summary: "Windows Microphone privacy allows desktop apps."),

        AppCapabilityAccessStatus.DeniedBySystem => new MicPrivacyStatus(
            MasterAllowed: false,
            DesktopAppsAllowed: false,
            MasterRaw: "DeniedBySystem (AppCapability)",
            NonPackagedRaw: "DeniedBySystem (AppCapability)",
            Summary: "Windows Microphone access is blocked by system privacy settings or organization policy."),

        AppCapabilityAccessStatus.UserPromptRequired => new MicPrivacyStatus(
            MasterAllowed: true,
            DesktopAppsAllowed: false,
            MasterRaw: "UserPromptRequired (AppCapability)",
            NonPackagedRaw: "UserPromptRequired (AppCapability)",
            Summary: "Windows requires confirmation before granting microphone access.",
            RequiresPrompt: true),

        _ => new MicPrivacyStatus(
            MasterAllowed: true,
            DesktopAppsAllowed: false,
            MasterRaw: $"{status} (AppCapability)",
            NonPackagedRaw: $"{status} (AppCapability)",
            Summary: "Windows Microphone access is turned OFF for desktop apps in Privacy & security settings."),
    };

    public static MicPrivacyStatus Evaluate(string? masterValue, string? nonPackagedValue, int? policyValue = null)
    {
        if (policyValue == 2)
        {
            return new MicPrivacyStatus(
                MasterAllowed: false,
                DesktopAppsAllowed: false,
                MasterRaw: "Force Deny (Policy)",
                NonPackagedRaw: nonPackagedValue ?? "Policy override",
                Summary: "Windows Microphone access is disabled by Group Policy (LetAppsAccessMicrophone = 2).");
        }

        if (policyValue == 1)
        {
            return new MicPrivacyStatus(
                MasterAllowed: true,
                DesktopAppsAllowed: true,
                MasterRaw: "Force Allow (Policy)",
                NonPackagedRaw: nonPackagedValue ?? "Policy override",
                Summary: "Windows Microphone privacy allows desktop apps.");
        }

        bool nonPackagedAllow = string.Equals(nonPackagedValue, "Allow", StringComparison.OrdinalIgnoreCase);
        bool desktopOk = !string.Equals(nonPackagedValue, "Deny", StringComparison.OrdinalIgnoreCase);
        bool masterOk = nonPackagedAllow || !string.Equals(masterValue, "Deny", StringComparison.OrdinalIgnoreCase);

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

    private static int? ReadDword(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(name) is int value ? value : null;
        }
        catch
        {
            return null;
        }
    }
}
