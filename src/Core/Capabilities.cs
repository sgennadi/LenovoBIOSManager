namespace LenovoBiosManager.Core;

public sealed record PasswordReport(uint? RawMask, string[] ReportedProtection, uint UnknownBits, bool Ambiguous)
{
    public string Summary => RawMask is null ? "Unknown" : RawMask == 0 ? "No password reported" :
        $"{string.Join(", ",ReportedProtection)}{(UnknownBits != 0 ? $" | Unknown bits 0x{UnknownBits:X}" : "")}{(Ambiguous ? " | Review required" : "")}";
}
public static class PasswordDecoder
{
    public static PasswordReport Decode(uint? mask)
    {
        if (mask is null) return new(null,[],0,true);
        uint value = mask.Value;
        var labels = new List<string>();
        if ((value & 1u) != 0) labels.Add("Power-on (POP)");
        if ((value & 2u) != 0) labels.Add("Supervisor (SVP)");
        if ((value & 4u) != 0) labels.Add("Disk 1 protection");
        if ((value & 8u) != 0) labels.Add("Disk 2 protection");
        if ((value & 16u) != 0) labels.Add("Disk 3 protection");
        if ((value & 32u) != 0) labels.Add("Disk 4 protection");
        if ((value & 64u) != 0) labels.Add("System Management (SMP)");
        if ((value & 128u) != 0) labels.Add("BIOS certificate flag");
        uint unknown = value & ~255u;
        return new(mask,labels.ToArray(),unknown,unknown != 0 || ((value & 128u) != 0 && value != 128u));
    }
}
public sealed record ChoiceReport(string Source, string[] Choices, bool EligibleForPilot, string Note);
public static class LegacyChoices
{
    // Older desktops can append an optional-value section to CurrentSetting.
    // Parse only an explicitly labelled, complete section. Never authorize a write
    // from these values, and never guess choices from the active value.
    public static string[] Read(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return [];
        const string marker = "[Optional:";
        int first = raw.IndexOf(marker,StringComparison.OrdinalIgnoreCase);
        if (first < 0 || first <= raw.IndexOf(',') ||
            raw.IndexOf(marker,first+marker.Length,StringComparison.OrdinalIgnoreCase)>=0) return [];
        int start = first+marker.Length;
        int end = raw.IndexOf(']',start);
        if (end <= start || raw[(end+1)..].Trim().TrimEnd(';').Trim().Length != 0) return [];
        string[] choices = raw[start..end].Split(',').Select(s=>s.Trim()).ToArray();
        if (choices.Length == 0 || choices.Any(s=>!Policy.IsSafeToken(s) || s.Contains('[') || s.Contains(']')) ||
            choices.Distinct(StringComparer.Ordinal).Count() != choices.Length) return [];
        return choices;
    }
}
public sealed record Capability(string Feature,string Detection,string Note);
public sealed record CapabilityReport(string Model,string ProductName,string FamilyHint,
    string BiosVersion,PasswordReport Password,Capability[] Features,string[] Warnings);
public static class BiosCapabilities
{
    public static string FamilyHint(Inventory inventory)
    {
        var name = $"{inventory.SystemFamily} {inventory.ProductName}";
        if (name.Contains("ThinkCentre",StringComparison.OrdinalIgnoreCase)) return "ThinkCentre";
        if (name.Contains("ThinkStation",StringComparison.OrdinalIgnoreCase)) return "ThinkStation";
        if (name.Contains("ThinkPad",StringComparison.OrdinalIgnoreCase)) return "ThinkPad";
        return "Unknown";
    }
    public static CapabilityReport Inspect(Inventory inventory)
    {
        var features = new List<Capability>();
        void Class(string feature,string name,string note) =>
            features.Add(new(feature,inventory.HasClass(name)?"Class detected":"Not detected",note));
        Class("Settings inventory","Lenovo_BiosSetting","Usable rows: "+inventory.Settings.Length);
        Class("Selection API","Lenovo_GetBiosSelections","Runtime result and parameter schema must still be checked.");
        int legacy=inventory.Settings.Count(s=>LegacyChoices.Read(s.Raw).Length>0);
        features.Add(new("Embedded desktop choices",legacy>0?"Reported":"Not detected",$"{legacy} setting rows; strict local desktop pilot only when eligible."));
        Class("Set setting","Lenovo_SetBiosSetting","Detected class does not prove write permission.");
        Class("Save settings","Lenovo_SaveBiosSettings","Only used by restricted pilot.");
        Class("Legacy password interface","Lenovo_SetBiosPassword","Detected class; separate existing-SVP rotation pilot checks eligibility.");
        Class("Opcode interface","Lenovo_WmiOpcodeInterface","Detected class; separate existing-SVP rotation pilot checks eligibility.");
        Class("Password state","Lenovo_BiosPasswordSettings",inventory.PasswordDescription);
        Class("Discard settings","Lenovo_DiscardBiosSettings","Detection only.");
        Class("Factory defaults","Lenovo_LoadDefaultSettings","Detection only.");
        features.Add(new("Current preview write policy",
            inventory.IsLenovo && inventory.PasswordState==0 && inventory.HasClass("Lenovo_SetBiosSetting") &&
            inventory.HasClass("Lenovo_SaveBiosSettings") && inventory.HasClass("Lenovo_GetBiosSelections") &&
            inventory.Warnings.Length==0 ? "Pilot prerequisites detected" : "Blocked",
            "Administrator, exact setting, fresh value, explicit API choices and backup still required."));
        var desktop=DesktopSettingPolicy.Inspect(inventory);
        features.Add(new("Local embedded-choice pilot",desktop.Eligible?"Prerequisites detected":"Blocked",desktop.Detail));
        return new(inventory.Model,inventory.ProductName,FamilyHint(inventory),inventory.BiosVersion,
            PasswordDecoder.Decode(inventory.PasswordState),features.ToArray(),inventory.Warnings);
    }
}
