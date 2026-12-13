namespace LenovoBiosManager.Core;

public sealed record RemoteSettingSnapshot(string Target,string DeviceHash,DateTimeOffset BootUtc,
    Inventory Inventory,string[] Choices);

public static class RemoteSettingEdit
{
    // Match the established desktop single-setting policy without weakening
    // the API-backed path or allowing fallback when an API exists but fails.
    public static AuthenticatedSettingCapability Inspect(Inventory inventory)
    {
        if(DesktopSettingPolicy.IsCandidate(inventory))return DesktopSettingPolicy.Inspect(inventory);
        if(inventory.PasswordState!=0)return AuthenticatedSettings.Inspect(inventory);
        if(!inventory.IsLenovo||inventory.Warnings.Length!=0||
            string.IsNullOrWhiteSpace(inventory.Model)||inventory.Model=="Unknown"||
            string.IsNullOrWhiteSpace(inventory.BiosVersion)||inventory.BiosVersion=="Unknown"||
            !inventory.HasClass("Lenovo_GetBiosSelections")||!inventory.HasClass("Lenovo_SetBiosSetting")||
            !inventory.HasClass("Lenovo_SaveBiosSettings"))
            return new("Unavailable",false,"Complete Lenovo inventory and explicit Set, Save and selection interfaces required.");
        return new("NoPassword",true,"Explicit firmware selections; no password reported.");
    }

    public static bool CanReview(Inventory inventory,Setting setting)=>ReviewBlockReason(inventory,setting) is null;

    public static string? ReviewBlockReason(Inventory inventory,Setting setting)
    {
        var capability=Inspect(inventory);
        if(!capability.Eligible)return capability.Detail;
        if(!Policy.IsPilotSetting(setting.Name)||!Policy.IsSafeToken(setting.Name))
            return "Read-only: outside the permitted write list.";
        var rows=inventory.Settings.Where(s=>s.Name.Equals(setting.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(rows.Length!=1||rows[0]!=setting)return "Setting missing or ambiguous.";
        if(DesktopSettingPolicy.IsCandidate(inventory))
        {
            var options=DesktopOptions.Read(setting);
            if(options is null)return "Complete embedded Optional choices required; no guessed values.";
            if(!Policy.IsPermittedValue(setting.Name,options.Current)||
                !options.Values.Any(v=>v!=options.Current&&Policy.IsPermittedValue(setting.Name,v)))
                return "No permitted alternative in the reported embedded choices.";
            return null;
        }
        return Policy.IsPermittedValue(setting.Name,setting.Value)&&setting.Value.Length<=256?null:
            "Current firmware value is not an eligible exact token.";
    }

    public static string Current(Inventory inventory,Setting setting)=>
        DesktopSettingPolicy.IsCandidate(inventory)?DesktopOptions.Read(setting)?.Current??
            throw new InvalidDataException("Complete embedded firmware choices required."):setting.Value;

    public static string? Reason(RemoteSettingSnapshot snapshot,Change change,DateTimeOffset now)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(snapshot.Target)||!WimReadiness.IsSha256(snapshot.DeviceHash)||
            snapshot.BootUtc==default||snapshot.BootUtc>now.AddMinutes(5)||
            snapshot.Inventory.CapturedAt>now.AddMinutes(5)||snapshot.Inventory.CapturedAt<now.AddMinutes(-10)||
            string.IsNullOrWhiteSpace(snapshot.Inventory.Model)||snapshot.Inventory.Model=="Unknown"||
            string.IsNullOrWhiteSpace(snapshot.Inventory.BiosVersion)||snapshot.Inventory.BiosVersion=="Unknown")
            return "Verified recent remote identity, boot and BIOS inventory required.";
        return ReviewChange(snapshot.Inventory,snapshot.Choices,change);
    }

    internal static string? ReviewChange(Inventory inventory,string[] choices,Change change)
    {
        if(choices.Length is <1 or >512||choices.Any(v=>v.Length>256||!Policy.IsSafeToken(v))||
            !choices.Contains(change.Expected,StringComparer.Ordinal))
            return "Firmware did not report a usable current value and selections.";
        var capability=Inspect(inventory);
        if(!capability.Eligible)return capability.Detail;
        if(DesktopSettingPolicy.IsCandidate(inventory))
        {
            var reason=DesktopSettingPolicy.Validate(inventory,change);
            if(reason is not null)return reason;
            var row=inventory.Settings.Single(s=>s.Name==change.Name);
            var embedded=DesktopOptions.Read(row);
            if(embedded is null||!choices.OrderBy(v=>v,StringComparer.Ordinal)
                .SequenceEqual(embedded.Values.OrderBy(v=>v,StringComparer.Ordinal)))
                return "Reviewed choices differ from the exact embedded firmware options.";
            return null;
        }
        return inventory.PasswordState==0?Policy.Validate(inventory,change,choices):
            AuthenticatedSettings.Validate(inventory,change,choices);
    }

    public static bool SameSnapshot(RemoteSettingSnapshot approved,RemoteSettingSnapshot fresh)=>
        approved.Target.Equals(fresh.Target,StringComparison.OrdinalIgnoreCase)&&
        approved.DeviceHash.Equals(fresh.DeviceHash,StringComparison.OrdinalIgnoreCase)&&
        approved.BootUtc==fresh.BootUtc&&FleetProfileDeployment.SameInventory(approved.Inventory,fresh.Inventory)&&
        approved.Choices.OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(fresh.Choices.OrderBy(v=>v,StringComparer.Ordinal));

    // Reservation is an exclusive durable local intent keyed by device and
    // boot. It coordinates this administrative workstation, not other hosts.
    // Never retry automatically, discard pending changes or reboot remotely.
    public static ApplyResult Apply(RemoteSettingSnapshot approved,Change change,
        Func<RemoteSettingSnapshot> read,Func<RemoteSettingSnapshot,Change,string> reserve,
        Func<Change,string> stage,Func<string> save,Func<DateTimeOffset> clock)
    {
        if(approved.Inventory.PasswordState!=0)return new("Blocked","Password-free remote mode required.");
        return ApplyCore(approved,change,read,reserve,(requested,backup)=>{
            if(!Policy.Success(stage(requested)))
                return new("StageFailed","Remote Set was not acknowledged. Save was not called; inspect pending state.",backup);
            if(!Policy.Success(save()))
                return new("SaveFailed","Remote Save was not acknowledged. Do not retry automatically.",backup);
            return new("SavedPendingReboot","Remote Save acknowledged. Restart separately and verify BIOS values.",backup);
        },clock);
    }

    public static ApplyResult ApplyAuthenticated(RemoteSettingSnapshot approved,Change change,string password,
        Func<RemoteSettingSnapshot> read,Func<RemoteSettingSnapshot,Change,string> reserve,
        IAuthenticatedSettingSession session,Func<DateTimeOffset> clock)
    {
        var capability=Inspect(approved.Inventory);
        if(!AuthenticatedSettings.SafePassword(capability,password))
            return new("Blocked","Remote authentication interface or password format unsupported.");
        return ApplyCore(approved,change,read,reserve,
            (requested,backup)=>AuthenticatedSettings.Execute(capability,requested,password,session,backup),clock);
    }

    private static ApplyResult ApplyCore(RemoteSettingSnapshot approved,Change change,
        Func<RemoteSettingSnapshot> read,Func<RemoteSettingSnapshot,Change,string> reserve,
        Func<Change,string,ApplyResult> execute,Func<DateTimeOffset> clock)
    {
        string? backup=null;bool attempted=false;
        try
        {
            if(Reason(approved,change,clock()) is string reason)return new("Blocked",reason);
            var fresh=read();
            if(!SameSnapshot(approved,fresh)||Reason(fresh,change,clock()) is not null)
                return new("Blocked","Remote inventory, identity or selections changed. Read again.");
            backup=reserve(fresh,change);
            var last=read();
            if(!SameSnapshot(fresh,last)||Reason(last,change,clock()) is not null)
                return new("Blocked","Remote state changed after intent creation; no stage attempted.",backup);
            attempted=true;
            return execute(change,backup);
        }
        catch(Exception ex)
        {
            return new(attempted?"UnknownWriteState":"Blocked",ex.GetType().Name+": "+
                (attempted?"Remote firmware state may be pending; inspect before retrying.":"Remote prerequisite or intent failed; no stage attempted."),backup);
        }
    }
}
