namespace LenovoBiosManager.Core;

public sealed record RemoteReviewedChoice(string Name,string[] Choices);
public sealed record RemoteSettingBatchSnapshot(string Target,string DeviceHash,DateTimeOffset BootUtc,
    Inventory Inventory,RemoteReviewedChoice[] Rows)
{
    public RemoteSettingSnapshot For(string name)=>new(Target,DeviceHash,BootUtc,Inventory,
        Rows.Single(r=>r.Name==name).Choices);
}

// One explicit device, one durable intent, one Save. Staging is not atomic.
public static class RemoteSettingBatch
{
    public static bool CanReview(Inventory inventory,IEnumerable<Setting> settings)
    {
        var rows=settings.Take(Policy.PilotSettingCount+1).ToArray();
        return rows.Length>0&&rows.Length<=Policy.PilotSettingCount&&
            !ProfileApplyPolicy.HasOverlappingSettings(rows.Select(r=>r.Name))&&
            rows.All(r=>RemoteSettingEdit.CanReview(inventory,r));
    }

    public static string? Reason(RemoteSettingBatchSnapshot state,IReadOnlyList<Change> changes,DateTimeOffset now)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(state.Target)||!WimReadiness.IsSha256(state.DeviceHash)||
            state.BootUtc==default||state.BootUtc>now.AddMinutes(5))
            return "Verified remote identity and boot required.";
        return ReviewReason(state.Inventory,state.Rows,changes,now);
    }

    internal static string? ReviewReason(Inventory inventory,RemoteReviewedChoice[] rows,IReadOnlyList<Change> changes,DateTimeOffset now)
    {
        if(inventory.CapturedAt>now.AddMinutes(5)||inventory.CapturedAt<now.AddMinutes(-10))
            return "Fresh BIOS inventory required. Read BIOS again.";
        if(rows is null||rows.Length is <1||rows.Length>Policy.PilotSettingCount||
            rows.Any(r=>r is null||!Policy.IsPilotSetting(r.Name)||r.Choices is null||
                r.Choices.Length is <1 or >512||
                r.Choices.Any(v=>v is null||v.Length>256||!Policy.IsSafeToken(v))||
                r.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=r.Choices.Length)||
            ProfileApplyPolicy.HasOverlappingSettings(rows.Select(r=>r.Name)))
            return "Invalid or overlapping reviewed setting list.";
        if(changes.Count is <1||changes.Count>rows.Length||
            changes.Any(c=>c is null||!rows.Any(r=>r.Name==c.Name))||
            ProfileApplyPolicy.HasOverlappingSettings(changes.Select(c=>c.Name)))
            return "Select at least one distinct reviewed change; overlapping aliases are blocked.";
        foreach(var row in rows)
        {
            var setting=inventory.Settings.Where(s=>s.Name==row.Name).Take(2).ToArray();
            if(setting.Length!=1||!RemoteSettingEdit.CanReview(inventory,setting[0])||
                !row.Choices.Contains(RemoteSettingEdit.Current(inventory,setting[0]),StringComparer.Ordinal))
                return "Reviewed setting or current firmware value unavailable.";
            if(DesktopSettingPolicy.IsCandidate(inventory)&&
                !row.Choices.OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(
                    DesktopOptions.Read(setting[0])!.Values.OrderBy(v=>v,StringComparer.Ordinal)))
                return "Embedded choices changed or incomplete.";
        }
        foreach(var change in changes)
            if(RemoteSettingEdit.ReviewChange(inventory,rows.Single(r=>r.Name==change.Name).Choices,change) is string reason)
                return change.Name+": "+reason;
        return null;
    }

    public static bool Same(RemoteSettingBatchSnapshot a,RemoteSettingBatchSnapshot b)=>
        a.Target.Equals(b.Target,StringComparison.OrdinalIgnoreCase)&&
        a.DeviceHash.Equals(b.DeviceHash,StringComparison.OrdinalIgnoreCase)&&a.BootUtc==b.BootUtc&&
        FleetProfileDeployment.SameInventory(a.Inventory,b.Inventory)&&
        SameRows(a.Rows,b.Rows);

    internal static bool SameRows(RemoteReviewedChoice[] a,RemoteReviewedChoice[] b)=>
        a.Length==b.Length&&a.Zip(b).All(pair=>
            pair.First.Name==pair.Second.Name&&pair.First.Choices.OrderBy(v=>v,StringComparer.Ordinal)
                .SequenceEqual(pair.Second.Choices.OrderBy(v=>v,StringComparer.Ordinal)));

    public static ProfileApplyResult Apply(RemoteSettingBatchSnapshot approved,IReadOnlyList<Change> changes,
        string? password,Func<RemoteSettingBatchSnapshot> read,
        Func<RemoteSettingBatchSnapshot,Change[],string> reserve,IAuthenticatedSettingSession session,
        Func<DateTimeOffset> clock)=>
        ApplyReviewed(approved,changes,password,read,reserve,session,clock,s=>s.Inventory,Reason,Same);

    // Both local and remote callers retain their distinct identity/locking
    // policy and use the same exact review, journal and stage/save sequence.
    internal static ProfileApplyResult ApplyReviewed<T>(T approved,IReadOnlyList<Change> changes,string? password,
        Func<T> read,Func<T,Change[],string> reserve,IAuthenticatedSettingSession session,
        Func<DateTimeOffset> clock,Func<T,Inventory> inventory,
        Func<T,IReadOnlyList<Change>,DateTimeOffset,string?> reasonFor,Func<T,T,bool> same)
    {
        string? backup=null;int staged=0;bool attempted=false,saved=false;
        ProfileApplyResult Result(string status,string message,bool rejected=false)=>
            new(status,message,staged,saved,backup){AuthenticationRejected=rejected};
        try
        {
            var requested=changes.ToArray();
            if(reasonFor(approved,requested,clock()) is string reason)return Result("Blocked",reason);
            var capability=RemoteSettingEdit.Inspect(inventory(approved));
            if(!capability.Eligible||(capability.Mode=="NoPassword"?password is not null:
                password is null||!AuthenticatedSettings.SafePassword(capability,password)))
                return Result("Blocked","Unsupported authentication input.");
            var fresh=read();
            if(reasonFor(fresh,requested,clock()) is not null||!same(approved,fresh))
                return Result("Blocked","BIOS inventory, identity or selections changed. Read again.");
            backup=reserve(fresh,requested);
            if(string.IsNullOrWhiteSpace(backup))throw new InvalidDataException("Missing durable intent.");
            var last=read();
            if(reasonFor(last,requested,clock()) is not null||!same(fresh,last))
                return Result("Blocked","BIOS state changed after intent creation. No stage attempted.");
            foreach(var change in requested)
            {
                attempted=true;
                string parameter=capability.Mode=="Legacy"?
                    $"{change.Name},{change.Desired},{password},ascii,us":$"{change.Name},{change.Desired}";
                string stage=session.Stage(parameter);
                if(!Policy.Success(stage))
                    return Result("StageFailed","Firmware rejected "+change.Name+". Save was not called. Inspect possible pending settings.",
                        capability.Mode!="NoPassword"&&FirmwareAuthentication.IsAccessDenied(stage));
                staged++;
            }
            if(capability.Mode=="Opcode")
            {
                string auth=session.Authenticate($"WmiOpcodePasswordAdmin:{password};");
                if(!Policy.Success(auth))
                    return Result("AuthenticationFailed","SVP authorization not acknowledged. Save was not called. Inspect pending settings.",
                        FirmwareAuthentication.IsAccessDenied(auth));
            }
            string result=session.Save(capability.Mode=="Legacy"?$"{password},ascii,us":null);
            if(!Policy.Success(result))
                return Result("SaveFailed","Save not acknowledged; inspect before any retry.",
                    capability.Mode!="NoPassword"&&FirmwareAuthentication.IsAccessDenied(result));
            saved=true;
            return Result("SavedPendingReboot","All stages and one Save acknowledged. Restart separately and verify every changed setting.");
        }
        catch(Exception)
        {
            return Result(attempted?"UnknownWriteState":"Blocked",attempted?
                "Firmware state may be pending; inspect before retrying. Details suppressed.":
                "Prerequisite or intent failed; no stage attempted.");
        }
    }
}
