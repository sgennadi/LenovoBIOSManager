namespace LenovoBiosManager.Core;

// Preserve the original WMI row and its raw Value in every inventory/snapshot.
// Only a complete, unambiguous embedded Optional section supplies a separate
// current value and explicit candidate list. No guessed values or aliases.
public sealed record DesktopOptions(string Current,string[] Values)
{
    public static DesktopOptions? Read(Setting row)
    {
        if(row.Raw.Length>16384||Codec.ParseSetting(row.Raw)!=row)return null;
        const string marker="[Optional:";
        int at=row.Value.IndexOf(marker,StringComparison.OrdinalIgnoreCase);
        if(at<=0)return null;
        string current=row.Value[..at];
        if(current.EndsWith(';'))current=current[..^1];
        string list=row.Value[(at+marker.Length)..];
        if(list.EndsWith(';'))list=list[..^1];
        if(!list.EndsWith(']'))return null;
        string[] values=list[..^1].Split(',');
        static bool Token(string s)=>Policy.IsSafeToken(s)&&s.Length<=256&&
            s.All(c=>char.IsAsciiLetterOrDigit(c)||c is ' ' or '-' or '_' or '.' or '(' or ')' or '/');
        if(!Token(current)||values.Length is <2 or >128||values.Any(v=>!Token(v))||
            values.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=values.Length||
            !values.Contains(current,StringComparer.Ordinal))return null;
        return new(current,values);
    }
}

public static class DesktopSettingPolicy
{
    // A separate local single-setting pilot. Do not change the existing
    // GetBiosSelections policy, profile, WinPE, remote planning or CLI paths.
    public static bool IsCandidate(Inventory inventory)
    {
        string identity=inventory.ProductName+" "+inventory.SystemFamily;
        bool centre=identity.Contains("ThinkCentre",StringComparison.OrdinalIgnoreCase),
            station=identity.Contains("ThinkStation",StringComparison.OrdinalIgnoreCase),
            pad=identity.Contains("ThinkPad",StringComparison.OrdinalIgnoreCase);
        return inventory.IsLenovo&&!inventory.HasClass("Lenovo_GetBiosSelections")&&
            !pad&&(centre!=station);
    }
    public static AuthenticatedSettingCapability Inspect(Inventory inventory)
    {
        static AuthenticatedSettingCapability Block(string reason)=>new("Unavailable",false,reason);
        if(!IsCandidate(inventory))return Block("Embedded-choice writing is limited to identified ThinkCentre/ThinkStation without GetBiosSelections.");
        if(inventory.Warnings.Length!=0||inventory.Settings.Length==0||
            string.IsNullOrWhiteSpace(inventory.Model)||inventory.Model=="Unknown"||
            string.IsNullOrWhiteSpace(inventory.BiosVersion)||inventory.BiosVersion=="Unknown")
            return Block("Complete desktop inventory required.");
        if(!inventory.HasClass("Lenovo_BiosSetting")||!inventory.HasClass("Lenovo_BiosPasswordSettings")||
            !inventory.HasClass("Lenovo_SetBiosSetting")||!inventory.HasClass("Lenovo_SaveBiosSettings"))
            return Block("Required desktop WMI inventory, Set and Save interfaces unavailable.");
        if(inventory.PasswordState==0)return new("NoPassword",true,"Embedded desktop choices; no password reported.");
        if(inventory.PasswordState==2&&inventory.HasClass("Lenovo_WmiOpcodeInterface"))
            return new("Opcode",true,"Embedded desktop choices; existing SVP via opcode.");
        return Block("This desktop pilot requires no password or SVP-only protection with the opcode interface.");
    }
    private static Setting? Find(Inventory inventory,string name)
    {
        var matches=inventory.Settings.Where(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length==1&&matches[0].Name==name?matches[0]:null;
    }
    public static string? Reason(Inventory inventory,Setting setting,string? desired)
    {
        var capability=Inspect(inventory);
        if(!capability.Eligible)return capability.Detail;
        if(!Policy.IsPilotSetting(setting.Name))return "Read-only: setting outside the permitted write list.";
        if(!Policy.IsSafeToken(setting.Name)||Find(inventory,setting.Name)!=setting)
            return "Setting missing, ambiguous or changed. Rescan.";
        var options=DesktopOptions.Read(setting);
        if(options is null)return "No complete, unambiguous embedded Optional choices for this setting.";
        if(!Policy.IsPermittedValue(setting.Name,options.Current))return "Current value outside the documented write vocabulary.";
        if(desired is null)return "Select a new value from the embedded firmware choices.";
        if(!Policy.IsPermittedValue(setting.Name,desired))return "Desired value outside the documented write vocabulary.";
        if(!options.Values.Contains(desired,StringComparer.Ordinal))return "Value not reported in embedded firmware choices.";
        if(desired==options.Current)return "No change necessary.";
        return null;
    }
    public static string? Validate(Inventory inventory,Change change)
    {
        var row=Find(inventory,change.Name);
        if(row is null)return "Setting missing or ambiguous.";
        var reason=Reason(inventory,row,change.Desired);
        if(reason is not null)return reason;
        return DesktopOptions.Read(row)!.Current==change.Expected?null:"Current value changed since preview; rescan.";
    }
    internal static bool SameApprovedSetting(Inventory approved,Inventory current,Change change)
    {
        return approved.IsLenovo&&current.IsLenovo&&approved.Manufacturer==current.Manufacturer&&
            approved.Model==current.Model&&approved.BiosVersion==current.BiosVersion&&
            approved.ProductName==current.ProductName&&approved.SystemFamily==current.SystemFamily&&
            approved.PasswordState==current.PasswordState&&Inspect(approved)==Inspect(current)&&
            approved.Classes.OrderBy(c=>c,StringComparer.Ordinal).SequenceEqual(current.Classes.OrderBy(c=>c,StringComparer.Ordinal))&&
            Find(approved,change.Name) is Setting row&&Find(current,change.Name)==row&&
            Validate(current,change) is null;
    }
}

public sealed class DesktopSettingService(IBiosProvider provider,Func<string,IAuthenticatedSettingSession> openSession)
{
    public ApplyResult Apply(Inventory approved,Change change,string password,string backupDirectory)
    {
        string? backup=null;
        bool attempted=false,owned=false;
        try
        {
            using var mutex=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
            try
            {
                try{owned=mutex.WaitOne(TimeSpan.Zero);}
                catch(AbandonedMutexException){owned=true;return new("Blocked","Previous BIOS writer interrupted. Inspect firmware before retrying.");}
                if(!owned)return new("Blocked","Another BIOS writer is running.");
                var reason=DesktopSettingPolicy.Validate(approved,change);
                if(reason is not null)return new("Blocked",reason);
                var capability=DesktopSettingPolicy.Inspect(approved);
                if(capability.Mode=="NoPassword"?password.Length!=0:!AuthenticatedSettings.SafePassword(capability,password))
                    return new("Blocked","Password or authentication format not supported by this desktop pilot.");
                // The exact raw approved row, all choices, model, password mask,
                // capabilities and WMI classes must match a fresh local scan.
                var first=provider.Scan();
                if(!DesktopSettingPolicy.SameApprovedSetting(approved,first,change))
                    return new("Blocked","Hardware, protection, current value or embedded choices changed. Rescan.");
                // Bind all actual methods and validate their schemas before writing.
                using var session=openSession(capability.Mode);
                Directory.CreateDirectory(backupDirectory);
                backup=Path.Combine(backupDirectory,$"desktop-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
                Codec.WriteInventory(backup,first);
                var last=provider.Scan();
                if(!DesktopSettingPolicy.SameApprovedSetting(approved,last,change)||
                    !first.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)
                        .SequenceEqual(last.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)))
                    return new("Blocked","Inventory changed after backup; no write attempted.",backup);
                attempted=true;
                if(capability.Mode=="Opcode")
                    return AuthenticatedSettings.Execute(capability,change,password,session,backup);
                // No password: no opcode call, no authentication fallback.
                if(!Policy.Success(session.Stage(change.Name+","+change.Desired)))
                    return new("StageFailed","Firmware did not acknowledge stage. Save was not called. Inspect pending state; no retry.",backup);
                if(!Policy.Success(session.Save(null)))
                    return new("SaveFailed","Firmware did not acknowledge Save. Inspect pending state; no retry.",backup);
                return new("SavedPendingReboot","Firmware acknowledged Save. Restart manually, then rescan to verify.",backup);
            }
            finally{if(owned)mutex.ReleaseMutex();}
        }
        catch(Exception)
        {
            return new(attempted?"UnknownWriteState":"Blocked",attempted?
                "Firmware outcome uncertain. Inspect before retrying. Details suppressed.":
                "Desktop pre-write checks or backup failed. No firmware write attempted.",backup);
        }
    }
}
