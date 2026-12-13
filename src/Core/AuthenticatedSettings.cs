namespace LenovoBiosManager.Core;

public sealed record AuthenticatedSettingCapability(string Mode,bool Eligible,string Detail);
public interface IAuthenticatedSettingSession:IDisposable
{
    string Stage(string parameter);
    string Authenticate(string parameter);
    string Save(string? parameter);
}
public static class AuthenticatedSettings
{
    public static AuthenticatedSettingCapability Inspect(Inventory inventory)
    {
        AuthenticatedSettingCapability Block(string reason)=>new("Unavailable",false,reason);
        if(!inventory.IsLenovo||inventory.Warnings.Length!=0||inventory.Settings.Length==0||
            string.IsNullOrWhiteSpace(inventory.Model)||inventory.Model=="Unknown"||
            string.IsNullOrWhiteSpace(inventory.BiosVersion)||inventory.BiosVersion=="Unknown")
            return Block("Complete Lenovo inventory required.");
        if(inventory.PasswordState is not uint mask||(mask&2u)==0||(mask&~67u)!=0)
            return Block("Existing SVP required; disk, certificate and unknown protection excluded.");
        string identity=$"{inventory.ProductName} {inventory.SystemFamily}";
        if(new[]{"ThinkPad","ThinkCentre","ThinkStation"}.Count(f=>identity.Contains(f,StringComparison.OrdinalIgnoreCase))!=1)
            return Block("Machine family unknown or ambiguous.");
        if(!inventory.HasClass("Lenovo_SetBiosSetting")||!inventory.HasClass("Lenovo_SaveBiosSettings")||
            !inventory.HasClass("Lenovo_GetBiosSelections"))
            return Block("Set, Save and explicit selections API required.");
        if(inventory.HasClass("Lenovo_WmiOpcodeInterface"))
            return new("Opcode",true,"Existing SVP; stage, authenticate, save.");
        if(inventory.HasClass("Lenovo_SetBiosPassword"))
            return new("Legacy",true,"Existing SVP; legacy ASCII/US parameters.");
        return Block("No supported authentication interface detected.");
    }
    public static bool SafePassword(AuthenticatedSettingCapability capability,string password)=>
        capability.Eligible&&capability.Mode is ("Opcode" or "Legacy")&&
        password.Length is >=1 and <=64&&password.All(c=>char.IsAsciiLetterOrDigit(c)||
            (capability.Mode=="Opcode"&&"!@#$%^&*()-_=+.".Contains(c)));
    public static string? Validate(Inventory inventory,Change change,string[] choices)
    {
        var capability=Inspect(inventory);
        if(!capability.Eligible)return capability.Detail;
        if(!Policy.IsSafeToken(change.Expected)||change.Name.Contains(':')||change.Desired.Contains(':'))
            return "Unsupported legacy metadata or command delimiter.";
        return Policy.ValidateCommon(inventory,change,choices);
    }
    public static ApplyResult Execute(AuthenticatedSettingCapability capability,Change change,string password,
        IAuthenticatedSettingSession session,string backup)
    {
        if(!SafePassword(capability,password)||!Policy.IsPilotSetting(change.Name)||
            !Policy.IsSafeToken(change.Name)||!Policy.IsPermittedValue(change.Name,change.Expected)||!Policy.IsPermittedValue(change.Name,change.Desired)||
            change.Name.Contains(':')||change.Desired.Contains(':')||change.Expected==change.Desired)
            return new("Blocked","Invalid authenticated change or password format.",backup);
        ApplyResult Stop(string status,string message,bool rejected=false)=>
            new ApplyResult(status,message+" No automatic retry, fallback or reboot.",backup){AuthenticationRejected=rejected};
        try
        {
            bool modern=capability.Mode=="Opcode";
            string stage=session.Stage(modern?$"{change.Name},{change.Desired}":
                $"{change.Name},{change.Desired},{password},ascii,us");
            if(!Policy.Success(stage))
                return Stop("StageFailed","Firmware did not acknowledge staging. Save was not called; pending state is possible.",FirmwareAuthentication.IsAccessDenied(stage));
            if(modern)
            {
                string auth=session.Authenticate($"WmiOpcodePasswordAdmin:{password};");
                if(!Policy.Success(auth))
                    return Stop("AuthenticationFailed","Firmware did not acknowledge authentication. Save was not called; inspect pending settings.",FirmwareAuthentication.IsAccessDenied(auth));
            }
            string save=session.Save(modern?null:$"{password},ascii,us");
            if(!Policy.Success(save))
                return Stop("SaveFailed","Firmware did not acknowledge Save; state may be pending.",FirmwareAuthentication.IsAccessDenied(save));
            return new("SavedPendingReboot","Firmware acknowledged Save. Restart manually, then verify the setting.",backup);
        }
        catch(Exception)
        {
            return Stop("UnknownWriteState","Firmware invocation failed; details suppressed to avoid credential exposure.");
        }
    }
}
public sealed class AuthenticatedSettingService(IBiosProvider provider,Func<string,IAuthenticatedSettingSession> openSession)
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
                catch(AbandonedMutexException){owned=true;return new("Blocked","Previous BIOS writer interrupted; inspect firmware before retrying.");}
                if(!owned)return new("Blocked","Another BIOS write is running.");
                var capability=AuthenticatedSettings.Inspect(approved);
                if(!AuthenticatedSettings.SafePassword(capability,password))
                    return new("Blocked","Authentication interface or password format unsupported.");
                var first=provider.Scan();
                string? reason=Check(first);
                if(reason is not null)return new("Blocked",reason);
                // Resolve all required method instances and parameter schemas
                // before the first invocation that can modify firmware.
                using var session=openSession(capability.Mode);
                Directory.CreateDirectory(backupDirectory);
                backup=Path.Combine(backupDirectory,$"authenticated-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
                Codec.WriteInventory(backup,first);
                var last=provider.Scan();
                reason=Check(last);
                if(reason is not null||!first.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)
                    .SequenceEqual(last.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)))
                    return new("Blocked",reason??"Inventory changed after backup.",backup);
                attempted=true;
                return AuthenticatedSettings.Execute(capability,change,password,session,backup);
                string? Check(Inventory current)
                {
                    if(current.Model!=approved.Model||current.BiosVersion!=approved.BiosVersion||
                        current.PasswordState!=approved.PasswordState||current.ProductName!=approved.ProductName||
                        current.SystemFamily!=approved.SystemFamily||
                        AuthenticatedSettings.Inspect(current)!=capability)
                        return "Hardware, BIOS or authentication capability changed.";
                    var pre=AuthenticatedSettings.Validate(current,change,[change.Desired]);
                    return pre??AuthenticatedSettings.Validate(current,change,provider.Selections(change.Name));
                }
            }
            finally{if(owned)mutex.ReleaseMutex();}
        }
        catch(Exception)
        {
            return new(attempted?"UnknownWriteState":"Blocked",attempted?
                "Authenticated operation outcome uncertain; inspect firmware before retrying.":
                "Pre-write checks or backup failed. No firmware write attempted.",backup);
        }
    }
}
