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
        if(state.Rows is null||state.Rows.Length is <1||state.Rows.Length>Policy.PilotSettingCount||
            state.Rows.Any(r=>r is null||!Policy.IsPilotSetting(r.Name)||r.Choices is null||
                r.Choices.Length is <1 or >512||
                r.Choices.Any(v=>v is null||v.Length>256||!Policy.IsSafeToken(v))||
                r.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=r.Choices.Length)||
            ProfileApplyPolicy.HasOverlappingSettings(state.Rows.Select(r=>r.Name)))
            return "Invalid or overlapping reviewed setting list.";
        if(changes.Count is <1||changes.Count>state.Rows.Length||
            changes.Any(c=>c is null||!state.Rows.Any(r=>r.Name==c.Name))||
            ProfileApplyPolicy.HasOverlappingSettings(changes.Select(c=>c.Name)))
            return "Select at least one distinct reviewed change; overlapping aliases are blocked.";
        foreach(var row in state.Rows)
        {
            var setting=state.Inventory.Settings.Where(s=>s.Name==row.Name).Take(2).ToArray();
            if(setting.Length!=1||!RemoteSettingEdit.CanReview(state.Inventory,setting[0])||
                !row.Choices.Contains(RemoteSettingEdit.Current(state.Inventory,setting[0]),StringComparer.Ordinal))
                return "Reviewed setting or current firmware value unavailable.";
            if(DesktopSettingPolicy.IsCandidate(state.Inventory)&&
                !row.Choices.OrderBy(v=>v,StringComparer.Ordinal).SequenceEqual(
                    DesktopOptions.Read(setting[0])!.Values.OrderBy(v=>v,StringComparer.Ordinal)))
                return "Embedded choices changed or incomplete.";
        }
        foreach(var change in changes)
            if(RemoteSettingEdit.Reason(state.For(change.Name),change,now) is string reason)
                return change.Name+": "+reason;
        return null;
    }

    public static bool Same(RemoteSettingBatchSnapshot a,RemoteSettingBatchSnapshot b)=>
        a.Target.Equals(b.Target,StringComparison.OrdinalIgnoreCase)&&
        a.DeviceHash.Equals(b.DeviceHash,StringComparison.OrdinalIgnoreCase)&&a.BootUtc==b.BootUtc&&
        FleetProfileDeployment.SameInventory(a.Inventory,b.Inventory)&&
        a.Rows.Length==b.Rows.Length&&a.Rows.Zip(b.Rows).All(pair=>
            pair.First.Name==pair.Second.Name&&pair.First.Choices.OrderBy(v=>v,StringComparer.Ordinal)
                .SequenceEqual(pair.Second.Choices.OrderBy(v=>v,StringComparer.Ordinal)));

    public static ProfileApplyResult Apply(RemoteSettingBatchSnapshot approved,IReadOnlyList<Change> changes,
        string? password,Func<RemoteSettingBatchSnapshot> read,
        Func<RemoteSettingBatchSnapshot,Change[],string> reserve,IAuthenticatedSettingSession session,
        Func<DateTimeOffset> clock)
    {
        string? backup=null;int staged=0;bool attempted=false,saved=false;
        ProfileApplyResult Result(string status,string message,bool rejected=false)=>
            new(status,message,staged,saved,backup){AuthenticationRejected=rejected};
        try
        {
            var requested=changes.ToArray();
            if(Reason(approved,requested,clock()) is string reason)return Result("Blocked",reason);
            var capability=RemoteSettingEdit.Inspect(approved.Inventory);
            if(!capability.Eligible||(capability.Mode=="NoPassword"?password is not null:
                password is null||!AuthenticatedSettings.SafePassword(capability,password)))
                return Result("Blocked","Unsupported authentication input.");
            var fresh=read();
            if(Reason(fresh,requested,clock()) is not null||!Same(approved,fresh))
                return Result("Blocked","Remote inventory, identity or selections changed. Read again.");
            backup=reserve(fresh,requested);
            if(string.IsNullOrWhiteSpace(backup))throw new InvalidDataException("Missing durable intent.");
            var last=read();
            if(Reason(last,requested,clock()) is not null||!Same(fresh,last))
                return Result("Blocked","Remote state changed after intent creation. No stage attempted.");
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
                "Remote firmware state may be pending; inspect before retrying. Details suppressed.":
                "Remote prerequisite or intent failed; no stage attempted.");
        }
    }
}
