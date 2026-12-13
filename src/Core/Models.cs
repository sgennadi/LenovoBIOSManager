using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record Setting(string Name, string Value, string Raw)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayValue=>DesktopOptions.Read(this)?.Current??Value;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Description=>BiosSettingHelp.Describe(Name);
    [System.Text.Json.Serialization.JsonIgnore]
    public string CurrentValueDescription=>BiosSettingHelp.ValueSummary(Name,DisplayValue);
}
public sealed record Inventory(string Manufacturer, string Model, string BiosVersion,
    uint? PasswordState, string[] Classes, Setting[] Settings, string[] Warnings,
    DateTimeOffset CapturedAt)
{
    public string ProductName { get; init; } = "";
    public string SystemFamily { get; init; } = "";
    public bool IsLenovo => string.Equals(Manufacturer?.Trim(),"LENOVO",StringComparison.OrdinalIgnoreCase);
    public string PasswordDescription => PasswordDecoder.Decode(PasswordState).Summary;
    public bool HasClass(string name) => Classes.Contains(name, StringComparer.OrdinalIgnoreCase);
}
public sealed record Change(string Name, string Expected, string Desired);
public sealed record ApplyResult(string Status, string Message, string? BackupPath = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AuthenticationRejected{get;init;}
}
public interface IBiosProvider
{
    Inventory Scan();
    string[] Selections(string name);
    string Stage(string name, string value);
    string Save();
}
public static class Codec
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static Setting? ParseSetting(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        int comma = raw.IndexOf(',');
        if (comma <= 0) return null;
        // Retain the exact reported case and the entire value, including commas.
        return new(raw[..comma], raw[(comma + 1)..], raw);
    }
    public static void WriteInventory(string path, Inventory inventory)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, inventory, Json);
        stream.Flush(true);
    }
}
public static class Policy
{
    // Pilot allow-list. Never infer aliases or write security/boot/storage settings.
    private static readonly HashSet<string> PilotNames = new(StringComparer.Ordinal)
    {
        "WakeOnLAN", "WakeonLAN", "WakeOnLANFromDock", "WakeOnLANDock",
        "AfterPowerLoss", "After Power Loss", "RestoreACPowerLoss", "ACPowerRecovery",
        "BootUpNumLockStatus", "OptionKeysDisplay"
    };
    public static bool IsPilotSetting(string name) => PilotNames.Contains(name);
    public static int PilotSettingCount=>PilotNames.Count;
    public static bool IsSafeToken(string value) => !string.IsNullOrWhiteSpace(value) &&
        value == value.Trim() && !value.Any(c => char.IsControl(c) || c is ',' or ';');
    // Additional documented desktop controls have a strict vocabulary.
    // The device must also report the exact desired value in its own choices.
    public static bool IsPermittedValue(string name,string value)=>IsPilotSetting(name)&&IsSafeToken(value)&&
        (name switch
        {
            "BootUpNumLockStatus"=>value is "On" or "Off",
            "OptionKeysDisplay"=>value is "Enabled" or "Disabled",
            _=>true
        });
    public static bool Success(string value) => value.Equals("Success", StringComparison.OrdinalIgnoreCase);
    public static string? Validate(Inventory inventory, Change change, string[] choices)
    {
        if (!inventory.IsLenovo) return "Not a Lenovo computer.";
        if (inventory.Warnings.Length > 0) return "Inventory contains warnings; write blocked.";
        if (inventory.PasswordState != 0) return "Password/certificate protection is present or unknown; write blocked.";
        return ValidateCommon(inventory,change,choices);
    }
    internal static string? ValidateCommon(Inventory inventory, Change change, string[] choices)
    {
        if (!inventory.IsLenovo || inventory.Warnings.Length > 0) return "Complete Lenovo inventory required.";
        if (!inventory.HasClass("Lenovo_SetBiosSetting") || !inventory.HasClass("Lenovo_SaveBiosSettings") ||
            !inventory.HasClass("Lenovo_GetBiosSelections")) return "Required WMI capabilities not detected.";
        if (!IsPilotSetting(change.Name)) return "Not in the preview write allow-list.";
        if (!IsSafeToken(change.Name) || !IsPermittedValue(change.Name,change.Desired) ||
            !IsPermittedValue(change.Name,change.Expected)) return "Invalid or unsupported setting/value format.";
        var matches = inventory.Settings.Where(s => s.Name.Equals(change.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Name != change.Name) return "Setting missing or ambiguous.";
        if (matches[0].Value != change.Expected) return "Current value changed since preview; rescan.";
        if (change.Expected == change.Desired) return "No change necessary.";
        if (!choices.Contains(change.Desired, StringComparer.Ordinal)) return "Value not reported by firmware.";
        return null;
    }
}
public sealed class ChangeService(IBiosProvider provider)
{
    public ApplyResult Apply(Change change, string backupDirectory)
    {
        // Cross-process exclusion for this application only, not other vendor tools.
        using var mutex = new Mutex(false, "Global\\LenovoBiosManager_Preview_Write");
        bool owned = false;
        try
        {
            try { owned = mutex.WaitOne(TimeSpan.Zero); }
            catch (AbandonedMutexException) { owned = true; return new("Blocked", "Previous writer exited unexpectedly. Reboot and inspect BIOS before retrying."); }
            if (!owned) return new("Blocked", "Another application instance is writing.");
            var inventory = provider.Scan();
            // Validate non-selection prerequisites before querying the method.
            var preliminary = Policy.Validate(inventory, change, [change.Desired]);
            if (preliminary is not null) return new("Blocked", preliminary);
            var validation = Policy.Validate(inventory, change, provider.Selections(change.Name));
            if (validation is not null) return new("Blocked", validation);
            Directory.CreateDirectory(backupDirectory);
            string backup = Path.Combine(backupDirectory, $"bios-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
            Codec.WriteInventory(backup, inventory); // No successful backup, no write.
            try
            {
                string staged = provider.Stage(change.Name, change.Desired);
                if (!Policy.Success(staged)) return new("StageFailed", $"Firmware returned: {staged}. Save was not called. Inspect and reboot before retrying.", backup);
                string saved = provider.Save();
                if (!Policy.Success(saved)) return new("SaveFailed", $"Firmware returned: {saved}. State may be pending. Do not retry automatically.", backup);
                return new("SavedPendingReboot", "Firmware acknowledged save. Restart manually, then rescan to verify. This is not yet a verified change.", backup);
            }
            catch (Exception ex)
            {
                return new("UnknownWriteState", $"WMI operation failed ({ex.GetType().Name}). A change may be pending; inspect before reboot/retry.", backup);
            }
        }
        finally { if (owned) mutex.ReleaseMutex(); }
    }
}
