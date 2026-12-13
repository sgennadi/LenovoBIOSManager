using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record ProfileApplyResult(string Status,string Message,int StagedCount,
    bool SaveAcknowledged,string? BackupPath=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AuthenticationRejected{get;init;}
    public bool RequiresReview=>Status is "StageFailed" or "AuthenticationFailed" or "SaveFailed" or "UnknownWriteState" or "SavedPendingReboot";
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
        "BootUpNumLockStatus"=>"NumLock",
        "OptionKeysDisplay"=>"OptionKeys",
        _=>"Unknown"
    };
    public static bool HasOverlappingSettings(IEnumerable<string> names)=>
        names.GroupBy(Group,StringComparer.Ordinal).Any(g=>g.Key=="Unknown"||g.Count()>1);

    public static string? BlockReason(SmartProfile profile,SmartProfilePlan plan)
    {
        SmartProfiles.Validate(profile);
        if(plan.AuthorizationMode is not ("PasswordFree" or "ExistingSVP"))
            return "Unrecognized profile authorization mode.";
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
                !Policy.IsPermittedValue(row.Name,row.Current)||
                (row.Status!="Matched"&&row.Status!="PilotCandidate")||
                (row.Status=="Matched")!=(row.Current==row.Desired))
                return "At least one row is blocked, unsupported, inconsistent or missing.";
        }
        if(HasOverlappingSettings(plan.Rows.Select(r=>r.Name)))
            return "Potentially overlapping parameter aliases in profile.";
        return null;
    }
    public static bool SamePlan(SmartProfilePlan a,SmartProfilePlan b)=>
        a.Profile==b.Profile&&a.SourceModel==b.SourceModel&&a.SourceBios==b.SourceBios&&
        a.TargetModel==b.TargetModel&&a.TargetBios==b.TargetBios&&
        a.SameModelAndBios==b.SameModelAndBios&&a.AuthorizationMode==b.AuthorizationMode&&a.Rows.SequenceEqual(b.Rows);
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
    public ProfileApplyResult Apply(SmartProfile profile,SmartProfilePlan approved,string backupDirectory)=>
        ApplyCore(profile,approved,backupDirectory,null,null,null);

    public ProfileApplyResult ApplyAuthenticated(SmartProfile profile,SmartProfilePlan approved,Inventory approvedInventory,
        string password,string backupDirectory,Func<string,IAuthenticatedSettingSession> openSession)=>
        ApplyCore(profile,approved,backupDirectory,approvedInventory,password,openSession);

    private ProfileApplyResult ApplyCore(SmartProfile profile,SmartProfilePlan approved,string backupDirectory,
        Inventory? approvedInventory,string? password,Func<string,IAuthenticatedSettingSession>? openSession)
    {
        bool protectedWrite=approvedInventory is not null;
        var capability=protectedWrite?AuthenticatedSettings.Inspect(approvedInventory!):null;
        bool SameAuth(Inventory current)=>protectedWrite&&current.Model==approvedInventory!.Model&&
            current.BiosVersion==approvedInventory.BiosVersion&&current.ProductName==approvedInventory.ProductName&&
            current.SystemFamily==approvedInventory.SystemFamily&&current.PasswordState==approvedInventory.PasswordState&&
            AuthenticatedSettings.Inspect(current)==capability;
        bool AuthStateOk(Inventory current)=>protectedWrite?SameAuth(current):current.PasswordState==0;
        string? backup=null;
        int staged=0;
        bool attempted=false,saveAcknowledged=false,owned=false;
        using var mutex=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
        ProfileApplyResult Result(string status,string message,bool rejected=false)=>
            new ProfileApplyResult(status,message,staged,saveAcknowledged,backup){AuthenticationRejected=rejected};
        try
        {
            try{owned=mutex.WaitOne(TimeSpan.Zero);}
            catch(AbandonedMutexException){owned=true;return Result("Blocked","Prior BIOS writer interrupted. Restart and inspect firmware before retrying.");}
            if(!owned)return Result("Blocked","Another application BIOS write is running.");
            var reason=ProfileApplyPolicy.BlockReason(profile,approved);
            if(reason is not null)return Result("Blocked",reason);
            if(approved.AuthorizationMode!=(protectedWrite?"ExistingSVP":"PasswordFree"))
                return Result("Blocked","Approved plan authorization mode does not match the selected operation.");
            if(protectedWrite&&(capability is null||password is null||openSession is null||
                !AuthenticatedSettings.SafePassword(capability,password)))
                return Result("Blocked","SVP interface or password format unsupported.");
            var inventory=provider.Scan();
            var fresh=SmartProfiles.Plan(profile,inventory,provider.Selections,protectedWrite);
            reason=ProfileApplyPolicy.BlockReason(profile,fresh);
            if(reason is not null||!ProfileApplyPolicy.SamePlan(approved,fresh))
                return Result("Blocked",reason??"Current plan differs from the approved preview. Preview again.");
            if(fresh.AllMatched)return Result("AlreadyMatched","All selected values already match; nothing written.");
            if(!AuthStateOk(inventory))return Result("Blocked","BIOS authentication state changed or is unsupported.");
            var changes=fresh.Rows.Where(r=>r.Status=="PilotCandidate")
                .Select(r=>new Change(r.Name,r.Current!,r.Desired)).ToArray();
            // Resolve all required protected method schemas before any mutation.
            using var session=protectedWrite?openSession!(capability!.Mode):null;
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
            var lastPlan=SmartProfiles.Plan(profile,lastInventory,provider.Selections,protectedWrite);
            if(!AuthStateOk(lastInventory)||ProfileApplyPolicy.BlockReason(profile,lastPlan) is not null||
                !ProfileApplyPolicy.SamePlan(fresh,lastPlan)||
                inventory.Model!=lastInventory.Model||inventory.BiosVersion!=lastInventory.BiosVersion||
                !inventory.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)
                    .SequenceEqual(lastInventory.Settings.OrderBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Raw,StringComparer.Ordinal)))
                return Result("Blocked","Inventory changed after backup; no setting staged.");
            foreach(var change in changes)
            {
                attempted=true;
                string stageResult=session is null?provider.Stage(change.Name,change.Desired):
                    session.Stage(capability!.Mode=="Opcode"?$"{change.Name},{change.Desired}":
                        $"{change.Name},{change.Desired},{password},ascii,us");
                if(!Policy.Success(stageResult))
                    return Record(Result("StageFailed","Firmware did not acknowledge a stage. Save was not called. Pending settings may remain; inspect before restart/retry.",
                        protectedWrite&&FirmwareAuthentication.IsAccessDenied(stageResult)));
                staged++;
            }
            // Lenovo recommends a single Save at the end of a multi-setting
            // session. This is NOT an atomic transaction or guaranteed rollback.
            if(session is not null&&capability!.Mode=="Opcode")
            {
                string auth=session.Authenticate($"WmiOpcodePasswordAdmin:{password};");
                if(!Policy.Success(auth))
                    return Record(Result("AuthenticationFailed","Firmware did not acknowledge SVP authorization. Save was not called; inspect pending state.",
                        FirmwareAuthentication.IsAccessDenied(auth)));
            }
            string saveResult=session is null?provider.Save():
                session.Save(capability!.Mode=="Opcode"?null:$"{password},ascii,us");
            if(!Policy.Success(saveResult))
                return Record(Result("SaveFailed","Firmware did not acknowledge Save. Do not retry automatically.",
                    protectedWrite&&FirmwareAuthentication.IsAccessDenied(saveResult)));
            saveAcknowledged=true;
            return Record(Result("SavedPendingReboot","All stages and one Save acknowledged. Restart manually and verify the profile."));
        }
        catch(Exception ex)
        {
            var result=Result(attempted?"UnknownWriteState":"Blocked",
                protectedWrite?(attempted?"Authenticated operation outcome uncertain. Inspect before retrying.":
                    "Authenticated pre-write check failed. No stage attempted."):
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
