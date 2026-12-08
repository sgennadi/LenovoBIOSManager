using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record FirmwareWaveJob(int Schema,DateTimeOffset CreatedUtc,DateTimeOffset CheckedUtc,
    string QueueSha256,FirmwareQueuePlan Queue,int Wave,string ShareRoot)
{
    public string Scope=>"Staging and read-only readiness only; never authorizes firmware execution.";
}
public sealed record FirmwareWaveSelection(string Status,string Message,FirmwareQueueTarget? Target=null);

public static class FirmwareWaveJobs
{
    private const int Limit=2*1024*1024;
    private static readonly TimeSpan JobLifetime=TimeSpan.FromHours(24),CheckLifetime=TimeSpan.FromMinutes(15);

    public static FirmwareWaveJob Create(FirmwareQueuePlan queue,string reviewedQueueSha256,FirmwareQueueReport check,
        string share,DateTimeOffset checkStartedUtc,DateTimeOffset now)
    {
        FirmwareQueue.Validate(queue,now);
        if(!WimReadiness.IsSha256(reviewedQueueSha256)||checkStartedUtc<queue.CreatedUtc||
            checkStartedUtc>now||now-checkStartedUtc>CheckLifetime||check.Status!="ReviewWave"||
            check.WaveForReview is not int wave||check.Results is null||
            check.Results.Length!=queue.Targets.Length||check.Results.Any(r=>r is null||!DirectoryInventoryPolicy.ValidFqdn(r.Target))||
            check.Results.Select(r=>r.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=queue.Targets.Length)
            throw new InvalidDataException("A fresh complete queue check with a wave for review is required.");
        var rows=check.Results.ToDictionary(r=>r.Target,StringComparer.OrdinalIgnoreCase);
        if(!queue.Targets.Any(t=>t.Wave==wave))
            throw new InvalidDataException("Unknown review wave.");
        foreach(var target in queue.Targets)
        {
            if(!rows.TryGetValue(target.Target,out var row)||row.Wave!=target.Wave||
                row.Status is not ("TargetVersionObserved" or "SourceUnchanged" or "SourceAfterRestart" or "UnexpectedVersion" or "Unverified"))
                throw new InvalidDataException("Incomplete or inconsistent queue observations.");
            if(target.Wave<wave&&(row.Status!="TargetVersionObserved"||
                !FirmwareVerification.SameVersion(row.BiosVersion,queue.Package.Candidate.Version))||
                target.Wave==wave&&(row.Status!="SourceUnchanged"||row.BiosVersion!=target.Before.BiosVersion))
                throw new InvalidDataException("Earlier waves or the selected wave have unresolved observations.");
        }
        var job=new FirmwareWaveJob(1,now,checkStartedUtc,reviewedQueueSha256.ToUpperInvariant(),
            queue,wave,FirmwareSharePolicy.ShareRoot(share));
        Validate(job,now);return job;
    }

    public static void Validate(FirmwareWaveJob job,DateTimeOffset now)
    {
        if(job.Schema!=1||job.Queue is null||!WimReadiness.IsSha256(job.QueueSha256)||
            job.QueueSha256!=job.QueueSha256.ToUpperInvariant()||
            job.CreatedUtc>now||now-job.CreatedUtc>JobLifetime||
            job.CheckedUtc<job.Queue.CreatedUtc||job.CheckedUtc>job.CreatedUtc||
            job.CreatedUtc-job.CheckedUtc>CheckLifetime||
            job.ShareRoot!=FirmwareSharePolicy.ShareRoot(job.ShareRoot))
            throw new InvalidDataException("Invalid, stale or expired staging job.");
        FirmwareQueue.Validate(job.Queue,now);
        if(!job.Queue.Targets.Any(t=>t.Wave==job.Wave))
            throw new InvalidDataException("Unknown staging wave.");
    }

    public static string Export(string path,FirmwareWaveJob job,DateTimeOffset now)
    {
        Validate(job,now);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(job,Codec.Json);
        if(bytes.Length is <=0 or >Limit)throw new InvalidDataException("Staging job exceeds size limit.");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(bytes);output.Flush(true);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static FirmwareWaveJob Load(string path,string approvedSha256,DateTimeOffset now)=>
        LoadCore(path,approvedSha256,now,false);

    // Reporting only: validate the job as it stood at creation. Never call
    // this historical loader from staging or execution.
    public static FirmwareWaveJob LoadForReporting(string path,string approvedSha256,DateTimeOffset now)=>
        LoadCore(path,approvedSha256,now,true);

    private static FirmwareWaveJob LoadCore(string path,string approvedSha256,DateTimeOffset now,bool historical)
    {
        if(!WimReadiness.IsSha256(approvedSha256))throw new ArgumentException("Independently reviewed job SHA-256 required.");
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >Limit)throw new InvalidDataException("Invalid staging job size.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
        if(input.ReadByte()!=-1||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(approvedSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Staging job bytes differ from the reviewed digest.");
        var job=JsonSerializer.Deserialize<FirmwareWaveJob>(bytes,Codec.Json)??throw new InvalidDataException("Empty staging job.");
        if(historical&&job.CreatedUtc>now)throw new InvalidDataException("Reporting job is in the future.");
        Validate(job,historical?job.CreatedUtc:now);return job;
    }

    public static FirmwareWaveSelection Select(FirmwareWaveJob job,FleetFirmwareDevice local,DateTimeOffset now)
    {
        Validate(job,now);
        if(!DirectoryInventoryPolicy.ValidFqdn(local.Target)||local.Status is "Unavailable" or "IdentityMismatch")
            return new("Blocked","Verified local domain identity required.");
        var target=job.Queue.Targets.SingleOrDefault(t=>t.Wave==job.Wave&&
            t.Target.Equals(local.Target,StringComparison.OrdinalIgnoreCase));
        if(target is null)return new("NotTargeted","This computer is not in the selected wave; no staging attempted.");
        var boot=local.Boot;
        if(local.Status!="Complete"||local.Model!=target.Model||local.MachineType!=job.Queue.MachineType||
            local.WindowsVersion!=job.Queue.WindowsVersion||local.BiosVersion!=target.Before.BiosVersion||
            !FirmwareVerification.ValidObservation(boot)||boot!.MachineType!=local.MachineType||
            boot.BiosVersion!=local.BiosVersion||boot.ObservedUtc<job.CreatedUtc||
            boot.ObservedUtc>now||boot.LastBootUtc<target.Before.LastBootUtc||
            !string.Equals(boot.DeviceHash,target.Before.DeviceHash,StringComparison.OrdinalIgnoreCase))
            return new("Blocked","Local model, domain identity, OS, original BIOS or boot observation differs.");
        // A later normal Windows startup is acceptable for staging only.
        // It does not advance or bypass the separate queue observation policy.
        return new("SelectedForStaging","Matching device in the selected wave. No flash authorization.",target);
    }
}
