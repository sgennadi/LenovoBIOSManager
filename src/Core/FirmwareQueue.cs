using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record FirmwareQueueTarget(string Target,string Model,int Wave,FirmwareBootObservation Before);
public sealed record FirmwareQueueExcluded(string Target,string Reason);
public sealed record FirmwareQueuePlan(int Schema,DateTimeOffset CreatedUtc,string MachineType,string WindowsVersion,
    FirmwareCacheEntry Package,int PilotCount,int WaveSize,FirmwareQueueTarget[] Targets,FirmwareQueueExcluded[] Excluded)
{
    public string Scope=>"Review-only wave plan. No execution, scheduling, or flash authorization.";
}
public sealed record FirmwareQueueObservation(string Target,int Wave,string Status,string Message,string? BiosVersion=null);
public sealed record FirmwareQueueReport(string Status,int? WaveForReview,FirmwareQueueObservation[] Results)
{
    public int ExitCode=>Status is "ReviewWave" or "CompleteObserved"?0:Status=="Cancelled"?130:3;
    public string Scope=>"Current CIM observations only. No installation permission or proof of package causality.";
}

public static class FirmwareQueue
{
    private static readonly TimeSpan Lifetime=TimeSpan.FromDays(7),MaxSnapshotAge=TimeSpan.FromHours(2);
    private static int Wave(int index,int pilot,int size)=>index<pilot?1:2+(index-pilot)/size;
    private static bool ValidModel(string? model,string mt)=>model is {Length:>0 and <=256}&&
        !model.Any(char.IsControl)&&FirmwareCatalog.MachineType(model)==mt;
    private static bool ValidTarget(string? value)=>DirectoryInventoryPolicy.ValidFqdn(value)&&
        value==value!.ToLowerInvariant();
    private static bool MatchingBoot(FleetFirmwareDevice d)=>FirmwareVerification.ValidObservation(d.Boot)&&
        d.Boot!.MachineType==d.MachineType&&d.Boot.BiosVersion==d.BiosVersion;
    private static bool FreshBefore(FirmwareBootObservation before,DateTimeOffset now)=>
        before.ObservedUtc<=now&&now-before.ObservedUtc<=MaxSnapshotAge;
    private static void Sizes(int pilot,int size)
    {
        if(pilot is <1 or >10||size is <1 or >50)
            throw new ArgumentException("Pilot count must be 1-10 and later wave size 1-50.");
    }

    public static FirmwareQueuePlan Create(FleetFirmwareReviewReport report,string mt,string os,string packageId,
        string packageSha,string signerSha,int pilot,int size,DateTimeOffset now)
    {
        Sizes(pilot,size);
        if(report.Status is not ("Complete" or "Partial")||report.StartedUtc>report.FinishedUtc||
            report.FinishedUtc>now||now-report.FinishedUtc>MaxSnapshotAge||
            report.Results is null||report.Results.Length is <1 or >RemoteBatchInventory.MaxTargets||
            report.Results.Any(r=>r?.Device is null||!ValidTarget(r.Device.Target))||
            report.Results.Select(r=>r.Device.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=report.Results.Length)
            throw new InvalidDataException("Invalid, cancelled or stale fleet catalog report.");
        var groups=report.Groups.Where(g=>g.MachineType==mt&&g.WindowsVersion==os).ToArray();
        if(groups.Length!=1||groups[0].Catalog.MachineType!=mt||groups[0].Catalog.WindowsVersion!=os)
            throw new InvalidDataException("Select one complete matching machine-type/OS catalog.");
        var group=groups[0];
        var package=FirmwareCachePolicy.Create(group.Catalog,packageId,packageSha,signerSha);
        var selected=new List<FleetFirmwareDevice>();var excluded=new List<FirmwareQueueExcluded>();
        foreach(var row in report.Results.OrderBy(r=>r.Device.Target,StringComparer.Ordinal))
        {
            var d=row.Device;
            string? reason=null;
            if(d.Status!="Complete"||row.Status!="ReviewCandidates"||d.MachineType!=mt||d.WindowsVersion!=os||
                !ValidModel(d.Model,mt)||!group.Targets.Contains(d.Target,StringComparer.Ordinal))
                reason="Not a matching complete candidate in the selected cohort.";
            else if(!MatchingBoot(d)||!FreshBefore(d.Boot!,now)||d.Boot!.ObservedUtc<report.StartedUtc||d.Boot.ObservedUtc>report.FinishedUtc)
                reason="Missing or stale device-bound boot observation.";
            else if(row.Candidates.Count(c=>c.Id==packageId)!=1||
                !FirmwareCachePolicy.SamePackage(row.Candidates.Single(c=>c.Id==packageId),package.Candidate)||
                FirmwareCatalog.Compare(d.BiosVersion,package.Candidate.Version)!="Higher revision (review)")
                reason="No recognized higher revision of this exact package.";
            if(reason is null)selected.Add(d);else excluded.Add(new(d.Target,reason));
        }
        if(selected.Count<pilot)throw new InvalidDataException("Too few matching candidates with complete boot identity for the requested pilot.");
        var targets=selected.Select((d,i)=>new FirmwareQueueTarget(d.Target,d.Model,Wave(i,pilot,size),d.Boot!)).ToArray();
        var plan=new FirmwareQueuePlan(1,now,mt,os,package,pilot,size,targets,excluded.ToArray());
        Validate(plan,now);return plan;
    }

    public static void Validate(FirmwareQueuePlan plan,DateTimeOffset now)
    {
        Sizes(plan.PilotCount,plan.WaveSize);
        if(plan.Schema!=1||plan.CreatedUtc>now||now-plan.CreatedUtc>Lifetime||
            plan.MachineType is not {Length:4}||FirmwareCatalog.MachineType(plan.MachineType)!=plan.MachineType||
            plan.WindowsVersion is not ("10" or "11")||plan.Package?.Candidate is null||
            plan.Targets is null||plan.Excluded is null||plan.Targets.Length<plan.PilotCount||
            plan.Targets.Length>RemoteBatchInventory.MaxTargets||plan.Excluded.Length>RemoteBatchInventory.MaxTargets||
            plan.Targets.Length+plan.Excluded.Length>RemoteBatchInventory.MaxTargets)
            throw new InvalidDataException("Invalid or expired queue plan.");
        var catalog=new FirmwareCatalogReport("ReviewCandidates",plan.MachineType,plan.WindowsVersion,"Unknown",
            FirmwareCatalog.CatalogUri(plan.MachineType,plan.WindowsVersion).AbsoluteUri,[plan.Package.Candidate],[]);
        var expected=FirmwareCachePolicy.Create(catalog,plan.Package.Candidate.Id,plan.Package.Sha256,plan.Package.CertificateSha256);
        if(!FirmwareCachePolicy.Matches(plan.Package,expected))
            throw new InvalidDataException("Invalid queue package metadata.");
        for(int i=0;i<plan.Targets.Length;i++)
        {
            var t=plan.Targets[i];
            if(t is null||!ValidTarget(t.Target)||!ValidModel(t.Model,plan.MachineType)||
                t.Wave!=Wave(i,plan.PilotCount,plan.WaveSize)||
                !FirmwareVerification.ValidObservation(t.Before)||t.Before.MachineType!=plan.MachineType||
                !FreshBefore(t.Before,plan.CreatedUtc)||
                FirmwareCatalog.Compare(t.Before.BiosVersion,plan.Package.Candidate.Version)!="Higher revision (review)"||
                i>0&&StringComparer.Ordinal.Compare(plan.Targets[i-1].Target,t.Target)>=0)
                throw new InvalidDataException("Invalid target or wave in queue.");
        }
        if(plan.Excluded.Any(t=>t is null||!ValidTarget(t.Target)||string.IsNullOrWhiteSpace(t.Reason)||t.Reason.Length>512)||
            plan.Targets.Select(t=>t.Target).Concat(plan.Excluded.Select(t=>t.Target)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=
                plan.Targets.Length+plan.Excluded.Length||
            plan.Targets.Select(t=>t.Before.DeviceHash).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Targets.Length)
            throw new InvalidDataException("Duplicate target or SMBIOS fingerprint, or invalid exclusion.");
    }

    public static string Export(string path,FirmwareQueuePlan plan,DateTimeOffset now)
    {
        Validate(plan,now);
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(plan,Codec.Json);
        if(data.Length is <=0 or >2*1024*1024)throw new InvalidDataException("Queue exceeds size limit.");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(data);output.Flush(true);
        return Convert.ToHexString(SHA256.HashData(data));
    }

    public static FirmwareQueuePlan Load(string path,string approvedSha256,DateTimeOffset now)
    {
        if(!WimReadiness.IsSha256(approvedSha256))throw new ArgumentException("Independently reviewed queue SHA-256 required.");
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >2*1024*1024)throw new InvalidDataException("Invalid queue file size.");
        byte[] data=new byte[(int)input.Length];input.ReadExactly(data);
        if(input.ReadByte()!=-1||!Convert.ToHexString(SHA256.HashData(data)).Equals(approvedSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Queue bytes differ from reviewed digest.");
        var plan=JsonSerializer.Deserialize<FirmwareQueuePlan>(data,Codec.Json)??throw new InvalidDataException("Empty queue.");
        Validate(plan,now);return plan;
    }

    public static FirmwareQueueObservation Observe(FirmwareQueuePlan plan,FirmwareQueueTarget target,FleetFirmwareDevice? current)
    {
        FirmwareQueueObservation Row(string status,string message)=>new(target.Target,target.Wave,status,message,current?.BiosVersion);
        if(current is null||current.Status!="Complete"||!MatchingBoot(current)||
            !string.Equals(current.Target,target.Target,StringComparison.OrdinalIgnoreCase)||
            current.Model!=target.Model||current.MachineType!=plan.MachineType||current.WindowsVersion!=plan.WindowsVersion||
            !string.Equals(current.Boot!.DeviceHash,target.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
            current.Boot.ObservedUtc<plan.CreatedUtc||current.Boot.LastBootUtc<target.Before.LastBootUtc)
            return Row("Unverified","Current device identity, OS, BIOS or boot observation unavailable or changed.");
        if(current.Boot.LastBootUtc==target.Before.LastBootUtc)
            return current.BiosVersion==target.Before.BiosVersion?
                Row("SourceUnchanged","Original BIOS and original Windows boot still observed; local readiness and independent approval required."):
                Row("Unverified","BIOS observation changed without a subsequent Windows boot.");
        if(current.Boot.LastBootUtc<=plan.CreatedUtc)
            return Row("Unverified","Later boot predates queue creation.");
        if(FirmwareVerification.SameVersion(current.BiosVersion,plan.Package.Candidate.Version))
            return Row("TargetVersionObserved","Expected BIOS version observed on same device after later Windows boot; not proof of package causality.");
        if(FirmwareVerification.SameVersion(current.BiosVersion,target.Before.BiosVersion))
            return Row("SourceAfterRestart","Source BIOS remains after a later Windows boot; review before proceeding.");
        return Row("UnexpectedVersion","Different BIOS observed after a later Windows boot; review required.");
    }

    public static async Task<FirmwareQueueReport> CheckAsync(FirmwareQueuePlan plan,Func<string,FleetFirmwareDevice> read,
        DateTimeOffset now,CancellationToken token=default)
    {
        Validate(plan,now);ArgumentNullException.ThrowIfNull(read);
        var results=new FirmwareQueueObservation?[plan.Targets.Length];int next=-1;
        void Worker()
        {
            while(!token.IsCancellationRequested)
            {
                int i=Interlocked.Increment(ref next);
                if(i>=plan.Targets.Length||token.IsCancellationRequested)return;
                var target=plan.Targets[i];
                try{results[i]=Observe(plan,target,read(target.Target));}
                catch(Exception ex){results[i]=new(target.Target,target.Wave,"Unverified","Inventory unavailable ("+ex.GetType().Name+").");}
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(4,plan.Targets.Length)).Select(_=>Task.Run(Worker))).ConfigureAwait(false);
        var rows=plan.Targets.Select((t,i)=>results[i]??new FirmwareQueueObservation(t.Target,t.Wave,"NotStarted","Cancelled before query.")).ToArray();
        if(token.IsCancellationRequested||rows.Any(r=>r.Status=="NotStarted"))return new("Cancelled",null,rows);
        foreach(var group in rows.GroupBy(r=>r.Wave).OrderBy(g=>g.Key))
        {
            if(group.All(r=>r.Status=="TargetVersionObserved"))continue;
            // A later wave is never displayed as available when this wave is incomplete.
            return group.All(r=>r.Status=="SourceUnchanged")?new("ReviewWave",group.Key,rows):new("Hold",null,rows);
        }
        return new("CompleteObserved",null,rows);
    }
}
