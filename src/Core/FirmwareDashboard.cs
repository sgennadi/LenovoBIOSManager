using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record FirmwareWaveResultReport(string Status,string Message,int ExitCode,DateTimeOffset CapturedUtc,
    string? Target=null,int? Wave=null,string? JobSha256=null,string? PackageSha256=null,string? ManifestSha256=null,
    FirmwareVerificationReport? Verification=null)
{
    public string Scope=>"Read-only local wave result; an observed BIOS version does not prove package causality.";
}
public sealed record FirmwareDashboardEvent(string Sha256,string Source,FirmwareWaveResultReport Report);
public sealed record FirmwareDashboardIssue(string Source,string Reason);
public sealed record FirmwareDashboardDevice(string Target,string Status,string Category,string Message,int? Wave,
    string? CurrentBios,string? TargetBios,DateTimeOffset? CapturedUtc,int HistoryCount,bool Stale);
public sealed record FirmwareDashboardSnapshot(DateTimeOffset ImportedUtc,string? JobSha256,bool Truncated,
    FirmwareDashboardDevice[] Devices,FirmwareDashboardEvent[] History,FirmwareDashboardIssue[] Issues,int Duplicates)
{
    public int Observed=>Devices.Count(x=>x.Category=="Observed");
    public int Waiting=>Devices.Count(x=>x.Category=="Waiting");
    public int Review=>Devices.Count(x=>x.Category=="Review");
    public int Errors=>Devices.Count(x=>x.Category=="Error");
    public int Missing=>Devices.Count(x=>x.Category=="Missing");
    public string Scope=>"Imported, unauthenticated client observations; no compliance, launch authorization or retry decision.";
}

public static class FirmwareDashboard
{
    public const int MaxFiles=5000,MaxBytes=256*1024,MaxDeviceFolders=5000;
    private static bool SafeText(string? s,int max)=>s is {Length:>0}&&s.Length<=max&&!string.IsNullOrWhiteSpace(s)&&
        !s.Any(char.IsControl);
    private static bool Version(string? s)=>SafeText(s,512)&&!s!.Equals("Unknown",StringComparison.OrdinalIgnoreCase);
    public static string? InvalidReason(FirmwareWaveResultReport? r,DateTimeOffset now)
    {
        if(r is null||!DirectoryInventoryPolicy.ValidFqdn(r.Target)||!SafeText(r.Message,8192)||
            !WimReadiness.IsSha256(r.JobSha256)||!WimReadiness.IsSha256(r.PackageSha256)||!WimReadiness.IsSha256(r.ManifestSha256)||
            r.CapturedUtc<=DateTimeOffset.UnixEpoch||r.CapturedUtc>now.AddMinutes(5)||
            r.Wave is <1 or >200)
            return "Missing or invalid device, timestamp, message or report pins.";
        int expected=r.Status switch
        {
            "TargetVersionObserved"=>0,"Blocked"=>2,
            "AwaitingRestartOrReview" or "NoAttempt" or "ReviewRequired"=>3,
            "SourceVersionStillPresent" or "TargetVersionNotObserved"=>4,_=>-1
        };
        if(expected<0||r.ExitCode!=expected)return "Unknown status or inconsistent exit code.";
        var v=r.Verification;
        if(r.Status is "TargetVersionObserved" or "AwaitingRestartOrReview" or "SourceVersionStillPresent" or "TargetVersionNotObserved")
        {
            if(r.Wave is null||v is null||v.Status!=r.Status||v.ExitCode!=expected||
                v.MachineType is not {Length:4}||FirmwareCatalog.MachineType(v.MachineType)!=v.MachineType||
                !Version(v.PreviousBios)||!Version(v.TargetBios)||!Version(v.CurrentBios)||
                v.PreviousBootUtc is not DateTimeOffset prior||v.CurrentBootUtc is not DateTimeOffset boot||
                v.ObservedUtc is not DateTimeOffset observed||prior<=DateTimeOffset.UnixEpoch||
                boot<prior||observed<boot||observed>r.CapturedUtc||r.CapturedUtc-observed>TimeSpan.FromMinutes(10))
                return "Verification evidence is missing or inconsistent.";
            if(r.Status=="AwaitingRestartOrReview"?boot!=prior:boot<=prior)
                return "Reported restart state contradicts boot timestamps.";
            bool isTarget=FirmwareVerification.SameVersion(v.CurrentBios,v.TargetBios),
                isSource=FirmwareVerification.SameVersion(v.CurrentBios,v.PreviousBios);
            if(FirmwareVerification.SameVersion(v.PreviousBios,v.TargetBios)||
                (r.Status=="TargetVersionObserved"&&!isTarget)||
                (r.Status=="SourceVersionStillPresent"&&!isSource)||
                (r.Status=="TargetVersionNotObserved"&&(isTarget||isSource)))
                return "Reported BIOS outcome contradicts observed versions.";
        }
        else if(v is not null&&(r.Status!="ReviewRequired"||v.Status!="Blocked"||v.ExitCode!=2))
            return "Unexpected verification data for this status.";
        return null;
    }

    public static FirmwareDashboardSnapshot Import(string directory,DateTimeOffset now,
        FirmwareWaveJob? job=null,string? jobHash=null,CancellationToken token=default)
    {
        if((job is null)!=(jobHash is null)||jobHash is not null&&!WimReadiness.IsSha256(jobHash))
            throw new ArgumentException("A pinned reporting job and its digest must be supplied together.");
        if(job is not null)
        {
            FirmwareWaveJobs.Validate(job,job.CreatedUtc);
            if(job.CreatedUtc>now)throw new InvalidDataException("Reporting job is in the future.");
        }
        directory=Path.GetFullPath(directory);
        var folder=new DirectoryInfo(directory);
        if(!folder.Exists||(folder.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Existing non-reparse report directory required.");
        var history=new List<FirmwareDashboardEvent>();var issues=new List<FirmwareDashboardIssue>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        int duplicate=0,count=0;bool truncated=false;
        IEnumerable<(FileInfo File,string? Device)> Candidates()
        {
            foreach(var f in folder.EnumerateFiles("*.json",SearchOption.TopDirectoryOnly))
                yield return (f,null);
            int dirs=0;
            foreach(var d in folder.EnumerateDirectories("*",SearchOption.TopDirectoryOnly))
            {
                token.ThrowIfCancellationRequested();
                if(++dirs>MaxDeviceFolders){truncated=true;yield break;}
                if(!DirectoryInventoryPolicy.ValidFqdn(d.Name))continue;
                FileInfo[] pending;
                try
                {
                    if((d.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    {issues.Add(new(d.Name,"Redirected or offline device folder."));continue;}
                    pending=d.EnumerateFiles("Report-*.json",SearchOption.TopDirectoryOnly).Take(MaxFiles+1).ToArray();
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {issues.Add(new(d.Name,ex.GetType().Name));continue;}
                foreach(var f in pending)yield return (f,d.Name);
            }
        }
        foreach(var (file,deviceFolder) in Candidates())
        {
            token.ThrowIfCancellationRequested();
            if(++count>MaxFiles){truncated=true;break;}
            string source=deviceFolder is null?file.Name:deviceFolder+"/"+file.Name;
            try
            {
                if((file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new InvalidDataException("Redirected or offline file.");
                using var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length is <=0 or >MaxBytes)throw new InvalidDataException("Report size outside limit.");
                byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
                if(input.ReadByte()!=-1)throw new InvalidDataException("Report grew while reading.");
                string sha=Convert.ToHexString(SHA256.HashData(bytes));
                if(deviceFolder is not null&&!string.Equals(file.Name,FirmwareReportDelivery.FileName(sha),StringComparison.Ordinal))
                    throw new InvalidDataException("Published report digest does not match its filename.");
                var report=JsonSerializer.Deserialize<FirmwareWaveResultReport>(bytes,Codec.Json);
                string? invalid=InvalidReason(report,now);
                if(invalid is not null)throw new InvalidDataException(invalid);
                var r=report!;
                if(deviceFolder is not null&&!string.Equals(deviceFolder,r.Target,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Report identity does not match device folder.");
                if(job is not null)
                {
                    if(!string.Equals(r.JobSha256,jobHash,StringComparison.OrdinalIgnoreCase))continue;
                    if(!FirmwareReportDelivery.MatchesJob(r,job,jobHash!))
                        throw new InvalidDataException("Report differs from reviewed job roster, package or BIOS.");
                }
                if(!seen.Add(sha)){duplicate++;continue;}
                history.Add(new(sha,source,r));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {issues.Add(new(source,ex is InvalidDataException?ex.Message:ex.GetType().Name));}
        }
        token.ThrowIfCancellationRequested();
        return Summarize(history,issues,duplicate,truncated,now,job,jobHash);
    }

    public static FirmwareDashboardSnapshot Summarize(IEnumerable<FirmwareDashboardEvent> events,
        IEnumerable<FirmwareDashboardIssue> issues,int duplicates,bool truncated,DateTimeOffset now,
        FirmwareWaveJob? job=null,string? jobHash=null)
    {
        var history=events.OrderByDescending(e=>e.Report.CapturedUtc).ThenBy(e=>e.Sha256,StringComparer.Ordinal).ToArray();
        var rows=new List<FirmwareDashboardDevice>();
        foreach(var group in history.GroupBy(e=>e.Report.Target!,StringComparer.OrdinalIgnoreCase))
        {
            var latest=group.First().Report;
            bool conflict=group.Where(e=>e.Report.CapturedUtc==latest.CapturedUtc).Select(e=>e.Report).Distinct().Count()>1;
            string status=conflict?"ConflictingReports":latest.Status;
            string category=status switch
            {
                "TargetVersionObserved"=>"Observed","AwaitingRestartOrReview"=>"Waiting","NoAttempt"=>"Waiting",
                "SourceVersionStillPresent" or "TargetVersionNotObserved" or "Blocked"=>"Error",_=>"Review"
            };
            rows.Add(new(group.Key.ToLowerInvariant(),status,category,
                conflict?"Conflicting latest observations; inspect all reports.":latest.Message,latest.Wave,
                conflict?null:latest.Verification?.CurrentBios,conflict?null:latest.Verification?.TargetBios,
                latest.CapturedUtc,group.Count(),now-latest.CapturedUtc>TimeSpan.FromHours(24)));
        }
        if(job is not null)
            foreach(var t in job.Queue.Targets.Where(t=>t.Wave==job.Wave))
                if(!rows.Any(r=>r.Target.Equals(t.Target,StringComparison.OrdinalIgnoreCase)))
                    rows.Add(new(t.Target,"NoReport","Missing","No matching valid report in this import. Not proof the computer is offline.",
                        t.Wave,null,job.Queue.Package.Candidate.Version,null,0,false));
        return new(now,jobHash,truncated,rows.OrderBy(r=>r.Target,StringComparer.Ordinal).ToArray(),
            history,issues.ToArray(),duplicates);
    }

    public static string Diagnostic(string status)=>status switch
    {
        "TargetVersionObserved"=>"Expected BIOS observed after a later boot. Review vendor evidence if full firmware compliance is required.",
        "AwaitingRestartOrReview"=>"No later Windows boot observed; inspect deployment and vendor logs. Do not force a reboot from this report.",
        "NoAttempt"=>"Inspect job targeting and local reservation directory. Do not infer a safe retry.",
        "SourceVersionStillPresent"=>"Source BIOS remains after restart. Check exact Lenovo updater log, package prerequisites and attempt journal.",
        "TargetVersionNotObserved"=>"Unexpected BIOS after restart. Check exact device, package and actual firmware version before any further action.",
        "NoReport"=>"Check reporting transport, job targeting and client availability; no result is not a successful update.",
        "ConflictingReports"=>"Review conflicting files and collection timestamps; verify directly on the intended computer.",
        _=>"Inspect protected local reservation, approved pins, identity, prerequisites and vendor logs; do not retry automatically."
    };
}
