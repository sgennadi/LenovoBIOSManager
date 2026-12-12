namespace LenovoBiosManager.Core;

public sealed record RemoteSettingSnapshot(string Target,string DeviceHash,DateTimeOffset BootUtc,
    Inventory Inventory,string[] Choices);

public static class RemoteSettingEdit
{
    public static string? Reason(RemoteSettingSnapshot snapshot,Change change,DateTimeOffset now)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(snapshot.Target)||!WimReadiness.IsSha256(snapshot.DeviceHash)||
            snapshot.BootUtc==default||snapshot.BootUtc>now.AddMinutes(5)||
            snapshot.Inventory.CapturedAt>now.AddMinutes(5)||snapshot.Inventory.CapturedAt<now.AddMinutes(-10)||
            string.IsNullOrWhiteSpace(snapshot.Inventory.Model)||snapshot.Inventory.Model=="Unknown"||
            string.IsNullOrWhiteSpace(snapshot.Inventory.BiosVersion)||snapshot.Inventory.BiosVersion=="Unknown")
            return "Verified recent remote identity, boot and BIOS inventory required.";
        if(snapshot.Choices.Length is <1 or >512||snapshot.Choices.Any(v=>v.Length>256||!Policy.IsSafeToken(v))||
            !snapshot.Choices.Contains(change.Expected,StringComparer.Ordinal))
            return "Firmware did not report a usable current value and selections.";
        return Policy.Validate(snapshot.Inventory,change,snapshot.Choices);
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
            if(!Policy.Success(stage(change)))
                return new("StageFailed","Remote Set was not acknowledged. Save was not called; inspect pending state.",backup);
            if(!Policy.Success(save()))
                return new("SaveFailed","Remote Save was not acknowledged. Do not retry automatically.",backup);
            return new("SavedPendingReboot","Remote Save acknowledged. Restart separately and verify BIOS values.",backup);
        }
        catch(Exception ex)
        {
            return new(attempted?"UnknownWriteState":"Blocked",ex.GetType().Name+": "+
                (attempted?"Remote firmware state may be pending; inspect before retrying.":"Remote prerequisite or intent failed; no stage attempted."),backup);
        }
    }
}
