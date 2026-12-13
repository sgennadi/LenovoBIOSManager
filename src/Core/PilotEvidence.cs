namespace LenovoBiosManager.Core;

public sealed record PilotChoiceEvidence(string Setting,string Status,int? ChoiceCount,bool? CurrentValueReported);
public sealed record PilotEvidenceReport(int SchemaVersion,string ApplicationVersion,string OsVersion,string Architecture,
    bool Elevated,DateTimeOffset CapturedAt,string Status,bool? IsLenovo,string? Model,string? ProductName,
    string? SystemFamily,string? BiosVersion,uint? PasswordState,int? SettingCount,int? WarningCount,
    string[] ObservedKnownClasses,PilotChoiceEvidence[] Choices,string[] ReviewReasons)
{
    public string Scope => "Local read-only observations, not hardware acceptance or authorization to write. Manual review required.";
    public int ExitCode => Status=="Observed"?0:Status=="NotLenovo"?2:3;
}

public static class PilotEvidence
{
    private static readonly string[] KnownClasses = ["Lenovo_BiosSetting","Lenovo_GetBiosSelections",
        "Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_BiosPasswordSettings",
        "Lenovo_WmiOpcodeInterface","Lenovo_SetBiosPassword","Lenovo_DiscardBiosSettings","Lenovo_LoadDefaultSettings"];
    private static readonly string[] PilotNames = ["WakeOnLAN","WakeonLAN","WakeOnLANFromDock","WakeOnLANDock",
        "AfterPowerLoss","After Power Loss","RestoreACPowerLoss","ACPowerRecovery","BootUpNumLockStatus","OptionKeysDisplay"];

    // Do not copy arbitrary firmware rows, warning/exception text, choice values or credentials.
    // Identity fields remain firmware-provided metadata, not guaranteed anonymous.
    private static string? Identity(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>128||value.Any(char.IsControl))return null;
        value=value.Trim();
        return value.Equals("Unknown",StringComparison.OrdinalIgnoreCase)?null:value;
    }

    public static PilotEvidenceReport Collect(IBiosProvider provider,string applicationVersion,
        Version osVersion,string architecture,bool elevated)
    {
        if(!ApplicationUpdates.ValidVersion(applicationVersion))throw new ArgumentException("Invalid application version.");
        string os=osVersion.ToString();
        var reasons=new List<string>();
        var choices=new List<PilotChoiceEvidence>();
        var classes=Array.Empty<string>();
        Inventory inventory;
        try { inventory=provider.Scan(); }
        catch(Exception)
        {
            return new(1,applicationVersion,os,architecture,elevated,DateTimeOffset.UtcNow,
                "Unavailable",null,null,null,null,null,null,null,null,[],[],["InventoryReadFailed"]);
        }
        if(!inventory.IsLenovo)
        {
            // Unknown identity is not proof that the computer is non-Lenovo.
            bool identified=Identity(inventory.Manufacturer) is not null;
            return new(1,applicationVersion,os,architecture,elevated,inventory.CapturedAt,
                identified?"NotLenovo":"Unavailable",identified?false:null,
                null,null,null,null,null,null,inventory.Warnings.Length,[],[],
                [identified?"NonLenovoManufacturer":"ManufacturerUnavailable"]);
        }
        var model=Identity(inventory.Model);
        var bios=Identity(inventory.BiosVersion);
        classes=KnownClasses.Where(inventory.HasClass).ToArray();
        if(model is null||bios is null)reasons.Add("IdentityIncomplete");
        if(inventory.Warnings.Length!=0)reasons.Add("InventoryWarnings");
        if(inventory.Settings.Length==0||!inventory.HasClass("Lenovo_BiosSetting"))reasons.Add("SettingsUnavailable");
        if(inventory.PasswordState is null||PasswordDecoder.Decode(inventory.PasswordState).Ambiguous)
            reasons.Add("PasswordStateUncertain");
        if(inventory.Settings.GroupBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
            reasons.Add("AmbiguousSettingNames");
        if(!inventory.HasClass("Lenovo_GetBiosSelections"))reasons.Add("SelectionApiUnavailable");

        // Only exact fixed allow-listed names, no stage/save or password operation.
        // Never query a choice for an ambiguous or missing exact setting.
        foreach(string name in PilotNames.Where(Policy.IsPilotSetting))
        {
            var exact=inventory.Settings.Where(s=>s.Name==name).ToArray();
            if(exact.Length==0)continue;
            if(inventory.Settings.Count(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase))!=1)
            { choices.Add(new(name,"Ambiguous",null,null)); continue; }
            if(!inventory.HasClass("Lenovo_GetBiosSelections"))
            { choices.Add(new(name,"NotTested",null,null)); continue; }
            try
            {
                var values=provider.Selections(name);
                if(values.Length==0||values.Any(v=>!Policy.IsPermittedValue(name,v))||
                    values.Distinct(StringComparer.Ordinal).Count()!=values.Length)
                { choices.Add(new(name,"Unavailable",null,null)); continue; }
                choices.Add(new(name,"Observed",values.Length,values.Contains(exact[0].Value,StringComparer.Ordinal)));
            }
            catch(Exception) { choices.Add(new(name,"Unavailable",null,null)); }
        }
        if(choices.Count==0)reasons.Add("NoPilotSettingObserved");
        if(choices.Any(c=>c.Status!="Observed"||c.CurrentValueReported!=true))
            reasons.Add("SelectionEvidenceIncomplete");
        return new(1,applicationVersion,os,architecture,elevated,inventory.CapturedAt,
            reasons.Count==0?"Observed":"ReviewRequired",true,model,Identity(inventory.ProductName),
            Identity(inventory.SystemFamily),bios,inventory.PasswordState,inventory.Settings.Length,
            inventory.Warnings.Length,classes,choices.ToArray(),reasons.ToArray());
    }
}
