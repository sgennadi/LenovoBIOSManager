using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record ProfileApplyResult(string Status,string Message,int StagedCount,
    bool SaveAcknowledged,string? BackupPath=null)
{
    public bool RequiresReview=>Status is "StageFailed" or "SaveFailed" or "UnknownWriteState" or "SavedPendingReboot";
}
public static class ProfileApplyPolicy
{
    // Aliases within a group may address the same firmware parameter. Do not
    // attempt multiple writes to that group, even if the labels differ.
    private static string Group(string name)=>name switch
    {
        "WakeOnLAN" or "WakeonLAN"=>"LAN",
        "WakeOnLANFromDock" or "WakeOnLANDock"=>"Dock",
        "AfterPowerLoss" or "After Power Loss" or "RestoreACPowerLoss" or "ACPowerRecovery"=>"AC",
        _=>"Unknown"
    };
    public static string? BlockReason(SmartProfile profile,SmartProfilePlan plan)
    {
        SmartProfiles.Validate(profile);
        if(!plan.SameModelAndBios||!string.Equals(profile.SourceModel,plan.TargetModel,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(profile.SourceBios,plan.TargetBios,StringComparison.OrdinalIgnoreCase)||
            plan.Profile!=profile.Name||plan.SourceModel!=profile.SourceModel||plan.SourceBios!=profile.SourceBios)
            return "Profile/plan model or firmware identity mismatch.";
        if(plan.Rows is null||plan.Rows.Length!=profile.Settings.Length||
            plan.Rows.Select(r=>r.Name).Distinct(StringComparer.Ordinal).Count()!=plan.Rows.Length)
            return "Incomplete or duplicate plan rows.";
        foreach(var row in plan.Rows)
        {
            var setting=profile.Settings.SingleOrDefault(s=>s.Name==row.Name);
            if(setting is null||setting.Desired!=row.Desired||row.Current is null||
                !Policy.IsSafeToken(row.Current)||
                (row.Status!="Matched"&&row.Status!="PilotCandidate")||
                (row.Status=="Matched")!=(row.Current==row.Desired))
                return "At least one row is blocked, unsupported, inconsistent or missing.";
        }
        if(plan.Rows.GroupBy(r=>Group(r.Name)).Any(g=>g.Count()>1))
            return "Potentially overlapping parameter aliases in profile.";
        return null;
    }
    public static bool SamePlan(SmartProfilePlan a,SmartProfilePlan b)=>
        a.Profile==b.Profile&&a.SourceModel==b.SourceModel&&a.SourceBios==b.SourceBios&&
        a.TargetModel==b.TargetModel&&a.TargetBios==b.TargetBios&&
        a.SameModelAndBios==b.SameModelAndBios&&a.Rows.SequenceEqual(b.Rows);
    public static SmartProfilePlan LoadPlan(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length is <=0 or >1048576)throw new InvalidDataException("Invalid plan size.");
        return JsonSerializer.Deserialize<SmartProfilePlan>(stream,Codec.Json)
            ??throw new InvalidDataException("Plan unavailable.");
    }
}
public sealed class ProfileApplyService(IBiosProvider provider)
{
    public ProfileApplyResult Apply(SmartProfile profile,SmartProfilePlan approved,string backupDirectory)
    {
        string? backup=null;
        int staged=0;
        bool attempted=false,saveAcknowledged=false,owned=false;
        using var mutex=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
        ProfileApplyResult Result(string status,string message)=>new(status,message,staged,saveAcknowledged,backup);
        try
        {
            try{owned=mutex.WaitOne(TimeSpan.Zero);}
            catch(AbandonedMutexException){owned=true;return Result("Blocked","Prior BIOS writer interrupted. Restart and inspect firmware before retrying.");}
            if(!owned)return Result("Blocked","Another application BIOS write is running.");
            var reason=ProfileApplyPolicy.BlockReason(profile,approved);
            if(reason is not null)return Result("Blocked",reason);
            var inventory=provider.Scan();
            var fresh=SmartProfiles.Plan(profile,inventory,provider.Selections);
            reason=ProfileApplyPolicy.BlockReason(profile,fresh);
            if(reason is not null||!ProfileApplyPolicy.SamePlan(approved,fresh))
                return Result("Blocked",reason??"Current plan differs from the approved preview. Preview again.");
            if(fresh.AllMatched)return Result("AlreadyMatched","All selected values already match; nothing written.");
            if(inventory.PasswordState!=0)return Result("Blocked","Password-free firmware required for this pilot.");
            var changes=fresh.Rows.Where(r=>r.Status=="PilotCandidate")
                .Select(r=>new Change(r.Name,r.Current!,r.Desired)).ToArray();
            Directory.CreateDirectory(backupDirectory);
            backup=Path.Combine(backupDirectory,$"profile-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
            // Flush the complete pre-write snapshot and intent before any stage.
            using(var stream=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,new{Schema=1,CreatedUtc=DateTimeOffset.UtcNow,
                    Inventory=inventory,Profile=profile,ApprovedPlan=approved,
                    Note="Pre-write inventory and intent only. Not a firmware rollback."},Codec.Json);
                stream.Flush(true);
            }
            var lastInventory=provider.Scan();
            var lastPlan=SmartProfiles.Plan(profile,lastInventory,provider.Selections);
            if(lastInventory.PasswordState!=0||ProfileApplyPolicy.BlockReason(profile,lastPlan) is not null||
                !ProfileApplyPolicy.SamePlan(fresh,lastPlan)||
                inventory.Model!=lastInventory.Model||inventory.BiosVersion!=lastInventory.BiosVersion||
                !inventory.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)
                    .SequenceEqual(lastInventory.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)))
                return Result("Blocked","Inventory changed after backup; no setting staged.");
            foreach(var change in changes)
            {
                attempted=true;
                if(!Policy.Success(provider.Stage(change.Name,change.Desired)))
                    return Record(Result("StageFailed","Firmware did not acknowledge a stage. Save was not called. Pending settings may remain; inspect before restart/retry."));
                staged++;
            }
            // Lenovo recommends a single Save at the end of a multi-setting
            // session. This is NOT an atomic transaction or guaranteed rollback.
            if(!Policy.Success(provider.Save()))
                return Record(Result("SaveFailed","Firmware did not acknowledge Save. Do not retry automatically."));
            saveAcknowledged=true;
            return Record(Result("SavedPendingReboot","All stages and one Save acknowledged. Restart manually and verify the profile."));
        }
        catch(Exception ex)
        {
            var result=Result(attempted?"UnknownWriteState":"Blocked",
                $"{ex.GetType().Name}: {(attempted?"Firmware state may be pending. Inspect before retrying.":"No stage attempted.")}");
            return attempted?Record(result):result;
        }
        finally{if(owned)mutex.ReleaseMutex();}

        ProfileApplyResult Record(ProfileApplyResult result)
        {
            if(backup is null)return result;
            try
            {
                using var stream=new FileStream(backup+".result.json",FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(stream,result,Codec.Json);stream.Flush(true);
                return result;
            }
            catch(Exception)
            {
                return result with{Message=result.Message+" Result journal could not be written; retain the pre-write backup."};
            }
        }
    }
}
