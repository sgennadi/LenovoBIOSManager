using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record ProfileObservedSetting(string Name,string Status);
public sealed record FleetProfileObservation(int Schema,string ManifestSha256,string Target,string DeviceHash,
    DateTimeOffset CapturedUtc,ProfileObservedSetting[] Settings)
{
    public string Status=>Settings.All(r=>r.Status=="Matched")?"ObservedMatched":
        Settings.Any(r=>r.Status=="Unavailable")?"Unavailable":"Differences";
    public int Matched=>Settings.Count(r=>r.Status=="Matched");
}
public sealed record FleetProfileObservationRow(string Target,string Status,int Matched,int Total,DateTimeOffset? CapturedUtc)
{
    public ProfileObservedSetting[] Settings {get;init;}=[];
}
public sealed record FleetProfileObservationDashboard(FleetProfileObservationRow[] Devices,int RejectedFiles,bool Truncated);

public static class FleetProfileObservations
{
    public const int MaxBytes=64*1024,MaxFiles=5000;
    private static FleetProfileTarget RequireTarget(FleetProfileManifest manifest,string target,string deviceHash)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||!WimReadiness.IsSha256(deviceHash))
            throw new InvalidDataException("Invalid local device identity.");
        var row=manifest.Targets.SingleOrDefault(r=>r.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(row is null||row.Status is not ("Ready" or "AlreadyMatched")||
            !string.Equals(row.DeviceHash,deviceHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("No eligible device-bound profile.");
        return row;
    }

    // Read-only observation, including after the deployment window has expired.
    // A matching snapshot does not establish a reboot, successful Save or causation.
    public static FleetProfileObservation Observe(FleetProfileManifest manifest,string hash,string target,
        string deviceHash,Inventory inventory,DateTimeOffset now)
    {
        FleetProfileDeployment.Validate(manifest);
        RequireTarget(manifest,target,deviceHash);
        bool complete=inventory.IsLenovo&&inventory.Warnings.Length==0&&inventory.Settings.Length>0&&
            string.Equals(inventory.Model,manifest.Profile.SourceModel,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(inventory.BiosVersion,manifest.Profile.SourceBios,StringComparison.OrdinalIgnoreCase);
        var settings=manifest.Profile.Settings.Select(s=>{
            var rows=inventory.Settings.Where(r=>r.Name.Equals(s.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            string status=!complete||rows.Length!=1||rows[0].Name!=s.Name?"Unavailable":
                rows[0].DisplayValue==s.Desired?"Matched":"Different";
            return new ProfileObservedSetting(s.Name,status);
        }).ToArray();
        var report=new FleetProfileObservation(1,hash.ToUpperInvariant(),target.ToLowerInvariant(),
            deviceHash.ToUpperInvariant(),now,settings);
        Validate(report,manifest,hash,now);
        return report;
    }

    public static void Validate(FleetProfileObservation report,FleetProfileManifest manifest,string hash,DateTimeOffset now)
    {
        if(report.Schema!=1||!WimReadiness.IsSha256(hash)||
            !string.Equals(report.ManifestSha256,hash,StringComparison.OrdinalIgnoreCase)||
            report.CapturedUtc==default||report.CapturedUtc<manifest.CreatedUtc.AddMinutes(-5)||
            report.CapturedUtc>now.AddMinutes(5)||report.Settings is null||
            report.Settings.Length!=manifest.Profile.Settings.Length)
            throw new InvalidDataException("Invalid observation schema, pin, timestamp or setting count.");
        RequireTarget(manifest,report.Target,report.DeviceHash);
        for(int i=0;i<report.Settings.Length;i++)
        {
            var row=report.Settings[i];
            if(row is null||row.Name!=manifest.Profile.Settings[i].Name||
                row.Status is not ("Matched" or "Different" or "Unavailable"))
                throw new InvalidDataException("Observation setting does not match the approved profile.");
        }
    }

    public static FleetProfileObservationDashboard Import(string folder,FleetProfileManifest manifest,string hash,
        DateTimeOffset now,CancellationToken cancellation=default)
    {
        FleetProfileDeployment.Validate(manifest);
        if(!WimReadiness.IsSha256(hash))throw new InvalidDataException("Approved manifest hash required.");
        var source=new DirectoryInfo(folder);
        if(!source.Exists||(source.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Report folder missing or a reparse point.");
        var latest=new Dictionary<string,FleetProfileObservation>(StringComparer.OrdinalIgnoreCase);
        var conflicts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count=0,rejected=0;bool truncated=false;
        IEnumerable<(FileInfo File,string? ExpectedTarget)> Files()
        {
            foreach(var file in source.EnumerateFiles("Profile-*.json",SearchOption.TopDirectoryOnly))
                yield return(file,null);
            // Only inspect explicitly known device folders, never recurse.
            foreach(var row in manifest.Targets)
            {
                cancellation.ThrowIfCancellationRequested();
                if(!FirmwareSilentPolicy.ValidRelativePath(row.Target))continue;
                var dir=new DirectoryInfo(Path.Combine(source.FullName,row.Target.ToLowerInvariant()));
                if(!dir.Exists)continue;
                FileInfo[] pending;
                try
                {
                    if((dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    {rejected++;continue;}
                    pending=dir.EnumerateFiles("Profile-*.json",SearchOption.TopDirectoryOnly).Take(MaxFiles+1).ToArray();
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {rejected++;continue;}
                foreach(var file in pending)yield return(file,row.Target);
            }
        }
        foreach(var (file,expectedTarget) in Files())
        {
            cancellation.ThrowIfCancellationRequested();
            if(++count>MaxFiles){truncated=true;break;}
            try
            {
                if((file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new InvalidDataException("Unsupported report file.");
                using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length is <=0 or >MaxBytes)throw new InvalidDataException("Report size outside limit.");
                var bytes=new byte[checked((int)stream.Length)];
                stream.ReadExactly(bytes);
                if(stream.ReadByte()!=-1)throw new InvalidDataException("Report length changed.");
                var report=JsonSerializer.Deserialize<FleetProfileObservation>(bytes,Codec.Json)
                    ??throw new InvalidDataException("Empty observation.");
                Validate(report,manifest,hash,now);
                if(expectedTarget is not null&&(!string.Equals(report.Target,expectedTarget,StringComparison.OrdinalIgnoreCase)||
                    file.Name!=FleetProfileReportDelivery.FileName(bytes)))
                    throw new InvalidDataException("Device folder or report filename mismatch.");
                if(!latest.TryGetValue(report.Target,out var old)||report.CapturedUtc>old.CapturedUtc)
                {latest[report.Target]=report;conflicts.Remove(report.Target);}
                else if(report.CapturedUtc==old.CapturedUtc&&!report.Settings.SequenceEqual(old.Settings))
                    conflicts.Add(report.Target);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
            {rejected++;}
        }
        var devices=manifest.Targets.Select(row=>{
            int total=manifest.Profile.Settings.Length;
            if(row.Status is not ("Ready" or "AlreadyMatched"))
                return new FleetProfileObservationRow(row.Target,"Plan"+row.Status,0,total,null);
            if(!latest.TryGetValue(row.Target,out var report))
                return new FleetProfileObservationRow(row.Target,"Waiting",0,total,null);
            if(conflicts.Contains(row.Target))
                return new FleetProfileObservationRow(row.Target,"ConflictingReports",0,total,report.CapturedUtc);
            return new FleetProfileObservationRow(row.Target,report.Status,report.Matched,total,report.CapturedUtc){Settings=report.Settings};
        }).ToArray();
        return new(devices,rejected,truncated);
    }
}
