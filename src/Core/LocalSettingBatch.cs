using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record LocalSettingBatchSnapshot(Inventory Inventory,RemoteReviewedChoice[] Rows);

// Explicit local review: no domain identity or remote endpoint needed.
public sealed class LocalSettingBatch(IBiosProvider provider,Func<string,IAuthenticatedSettingSession> openSession)
{
    public static string? Reason(LocalSettingBatchSnapshot state,IReadOnlyList<Change> changes,DateTimeOffset now)=>
        RemoteSettingBatch.ReviewReason(state.Inventory,state.Rows,changes,now);

    public static bool Same(LocalSettingBatchSnapshot a,LocalSettingBatchSnapshot b)=>
        FleetProfileDeployment.SameInventory(a.Inventory,b.Inventory)&&RemoteSettingBatch.SameRows(a.Rows,b.Rows);

    public LocalSettingBatchSnapshot Review(Inventory approved,IEnumerable<string> names)
    {
        var requested=names.Take(Policy.PilotSettingCount+1).ToArray();
        if(requested.Length==0||requested.Length>Policy.PilotSettingCount||ProfileApplyPolicy.HasOverlappingSettings(requested))
            throw new InvalidDataException("Distinct supported settings required.");
        var current=provider.Scan();
        if(!FleetProfileDeployment.SameInventory(approved,current))
            throw new InvalidDataException("Local inventory changed. Scan again.");
        var rows=new List<RemoteReviewedChoice>();
        foreach(string name in requested)
        {
            var matches=current.Settings.Where(r=>r.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(matches.Length!=1||matches[0].Name!=name||!RemoteSettingEdit.CanReview(current,matches[0]))
                throw new InvalidDataException("Unsupported, ambiguous or changed setting.");
            var choices=DesktopSettingPolicy.IsCandidate(current)?DesktopOptions.Read(matches[0])!.Values:provider.Selections(name);
            if(choices is null||choices.Length is <1 or >512||
                choices.Any(v=>v is null||v.Length>256||!Policy.IsSafeToken(v))||
                choices.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=choices.Length||
                !choices.Contains(RemoteSettingEdit.Current(current,matches[0]),StringComparer.Ordinal))
                throw new InvalidDataException("Complete exact firmware choices unavailable: "+name);
            rows.Add(new(name,choices));
        }
        var last=provider.Scan();
        if(!FleetProfileDeployment.SameInventory(current,last))
            throw new InvalidDataException("Inventory changed during choice review. Scan again.");
        return new(last,rows.ToArray());
    }

    public ProfileApplyResult Apply(LocalSettingBatchSnapshot approved,IReadOnlyList<Change> changes,string? password,string backupDirectory)
    {
        string? backup=null;bool owned=false;
        using var mutex=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
        try
        {
            try{owned=mutex.WaitOne(TimeSpan.Zero);}
            catch(AbandonedMutexException){owned=true;return new("Blocked","Previous writer interrupted. Inspect firmware before retrying.",0,false);}
            if(!owned)return new("Blocked","Another local BIOS operation is running.",0,false);
            var requested=changes.ToArray();
            if(Reason(approved,requested,DateTimeOffset.UtcNow) is string reason)return new("Blocked",reason,0,false);
            var capability=RemoteSettingEdit.Inspect(approved.Inventory);
            if(!capability.Eligible||(capability.Mode=="NoPassword"?password is not null:
                password is null||!AuthenticatedSettings.SafePassword(capability,password)))
                return new("Blocked","Unsupported authentication input.",0,false);
            // Bind all native method schemas before the first possible mutation.
            using var session=openSession(capability.Mode);
            LocalSettingBatchSnapshot Read()=>Review(approved.Inventory,approved.Rows.Select(r=>r.Name));
            string Reserve(LocalSettingBatchSnapshot fresh,Change[] batch)
            {
                Directory.CreateDirectory(backupDirectory);
                backup=Path.Combine(backupDirectory,"local-batch-"+Guid.NewGuid().ToString("N")+".json");
                using var stream=new FileStream(backup,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(stream,new{Schema=1,CreatedUtc=DateTimeOffset.UtcNow,Snapshot=fresh,Changes=batch,
                    Note="Pre-write inventory and intent; not rollback or verification."},Codec.Json);
                stream.Flush(true);return backup;
            }
            var result=RemoteSettingBatch.ApplyReviewed(approved,requested,password,Read,Reserve,session,
                ()=>DateTimeOffset.UtcNow,s=>s.Inventory,Reason,Same);
            if(result.BackupPath is string path)
            {
                try
                {
                    using var stream=new FileStream(path+".result.json",FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    JsonSerializer.Serialize(stream,result,Codec.Json);stream.Flush(true);
                }
                catch(Exception){result=result with{Message=result.Message+" Outcome journal unavailable; retain intent."};}
            }
            return result;
        }
        catch(Exception)
        {
            return new("Blocked","Local batch prerequisites unavailable; inspect any retained intent.",0,false,backup);
        }
        finally{if(owned)mutex.ReleaseMutex();}
    }
}
