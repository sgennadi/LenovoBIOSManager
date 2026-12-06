using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record FleetManifestExport(string Path,string Sha256,int ReadyCount,int AlreadyMatchedCount,int BlockedCount);
public sealed record FleetProfileTarget(string Target,string Status,string Message,string? DeviceHash=null,
    SmartProfilePlan? Plan=null);
public sealed record FleetProfileManifest(int Schema,DateTimeOffset CreatedUtc,SmartProfile Profile,FleetProfileTarget[] Targets)
{
    public int ReadyCount=>Targets.Count(t=>t.Status=="Ready");
    public int AlreadyMatchedCount=>Targets.Count(t=>t.Status=="AlreadyMatched");
    public int BlockedCount=>Targets.Length-ReadyCount-AlreadyMatchedCount;
    public int ExitCode=>BlockedCount==0?0:3;
}
public static class FleetProfileDeployment
{
    public static FleetProfileTarget Prepare(string target,string deviceHash,SmartProfile profile,
        Inventory inventory,Func<string,string[]> selections)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||!WimReadiness.IsSha256(deviceHash))
            return new(target,"Blocked","Target identity unavailable.");
        SmartProfiles.Validate(profile);
        if(!inventory.IsLenovo||inventory.Warnings.Length!=0||inventory.PasswordState!=0||
            inventory.Settings.Length==0||
            !string.Equals(profile.SourceModel,inventory.Model,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(profile.SourceBios,inventory.BiosVersion,StringComparison.OrdinalIgnoreCase)||
            profile.SourceModel.Equals("Unknown",StringComparison.OrdinalIgnoreCase)||
            profile.SourceBios.Equals("Unknown",StringComparison.OrdinalIgnoreCase)||
            profile.Settings.Any(s=>inventory.Settings.Count(x=>x.Name.Equals(s.Name,StringComparison.OrdinalIgnoreCase))!=1))
            return new(target,"Blocked","Incomplete, protected, ambiguous or incompatible Lenovo inventory.");
        var plan=SmartProfiles.Plan(profile,inventory,selections);
        var reason=ProfileApplyPolicy.BlockReason(profile,plan);
        return reason is not null?new(target,"Blocked",reason,deviceHash,plan):
            new(target,plan.AllMatched?"AlreadyMatched":"Ready",
                "Read-only plan; no write attempted. A fresh local validation is required.",deviceHash,plan);
    }

    public static bool SameInventory(Inventory a,Inventory b)=>
        a.IsLenovo&&b.IsLenovo&&a.Model==b.Model&&a.BiosVersion==b.BiosVersion&&
        a.PasswordState==b.PasswordState&&a.ProductName==b.ProductName&&a.SystemFamily==b.SystemFamily&&
        a.Warnings.Length==0&&b.Warnings.Length==0&&
        a.Classes.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(b.Classes.OrderBy(x=>x,StringComparer.Ordinal))&&
        a.Settings.OrderBy(x=>x.Name,StringComparer.Ordinal).ThenBy(x=>x.Raw,StringComparer.Ordinal)
            .SequenceEqual(b.Settings.OrderBy(x=>x.Name,StringComparer.Ordinal).ThenBy(x=>x.Raw,StringComparer.Ordinal));

    public static async Task<FleetProfileManifest> PlanAsync(SmartProfile profile,IEnumerable<string> targets,
        Func<string,SmartProfile,FleetProfileTarget> plan,int parallelism=4,CancellationToken cancellation=default)
    {
        SmartProfiles.Validate(profile);
        string[] names=RemoteBatchInventory.Targets(targets);
        if(parallelism is <1 or >8)throw new ArgumentOutOfRangeException(nameof(parallelism));
        var results=new FleetProfileTarget?[names.Length];
        int next=-1;
        void Worker()
        {
            while(!cancellation.IsCancellationRequested)
            {
                int index=Interlocked.Increment(ref next);
                if(index>=names.Length||cancellation.IsCancellationRequested)return;
                string target=names[index];
                try
                {
                    var row=plan(target,profile);
                    if(row is null||!target.Equals(row.Target,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Planner returned a mismatched target.");
                    results[index]=row;
                }
                catch(Exception ex){results[index]=new(target,"Blocked","Plan unavailable ("+ex.GetType().Name+").");}
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(names.Length,parallelism))
            .Select(_=>Task.Run(Worker))).ConfigureAwait(false);
        var rows=names.Select((n,i)=>results[i]??new FleetProfileTarget(n,"NotStarted","Cancelled before planning.")).ToArray();
        // Duplicate SMBIOS UUIDs are possible. Do not approve either target.
        var duplicate=rows.Where(r=>r.DeviceHash is not null).GroupBy(r=>r.DeviceHash!,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        rows=rows.Select(r=>r.DeviceHash is not null&&duplicate.Contains(r.DeviceHash)?
            new FleetProfileTarget(r.Target,"Blocked","Duplicate device fingerprint in selected fleet."):r).ToArray();
        var manifest=new FleetProfileManifest(1,DateTimeOffset.UtcNow,profile,rows);
        Validate(manifest);
        return manifest;
    }

    public static void Validate(FleetProfileManifest manifest)
    {
        if(manifest.Schema!=1||manifest.CreatedUtc==default||manifest.Profile is null||manifest.Targets is null||
            manifest.Targets.Length is <1 or >RemoteBatchInventory.MaxTargets||
            manifest.Targets.Any(r=>r is null||!DirectoryInventoryPolicy.ValidFqdn(r.Target)||
                r.Status is not ("Ready" or "AlreadyMatched" or "Blocked" or "NotStarted"))||
            manifest.Targets.Select(r=>r.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=manifest.Targets.Length)
            throw new InvalidDataException("Invalid fleet manifest or target list.");
        SmartProfiles.Validate(manifest.Profile);
        var eligible=manifest.Targets.Where(r=>r.Status is "Ready" or "AlreadyMatched").ToArray();
        if(eligible.Any(r=>!WimReadiness.IsSha256(r.DeviceHash)||r.Plan is null||
                r.Plan.AuthorizationMode!="PasswordFree"||r.Plan.Rows is null||r.Plan.Rows.Any(x=>x is null)||
                ProfileApplyPolicy.BlockReason(manifest.Profile,r.Plan) is not null||
                r.Plan.AllMatched!=(r.Status=="AlreadyMatched"))||
            eligible.Select(r=>r.DeviceHash).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=eligible.Length)
            throw new InvalidDataException("Invalid eligible target plan or duplicate device fingerprint.");
    }

    // One export implementation for both UI and CLI. Serialize once and
    // hash exactly the bytes written; an existing file is never replaced.
    public static FleetManifestExport Export(string path,FleetProfileManifest manifest)
    {
        Validate(manifest);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,Codec.Json);
        if(bytes.Length is <=0 or >33554432)throw new InvalidDataException("Fleet manifest exceeds size limit.");
        string full=Path.GetFullPath(path);
        using(var output=new FileStream(full,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {output.Write(bytes);output.Flush(true);}
        return new(full,Convert.ToHexString(SHA256.HashData(bytes)),manifest.ReadyCount,
            manifest.AlreadyMatchedCount,manifest.BlockedCount);
    }

    public static FleetProfileManifest LoadApproved(Stream input,string hash)
    {
        if(!WimReadiness.IsSha256(hash)||!input.CanSeek||input.Length is <=0 or >33554432)
            throw new InvalidDataException("Approved manifest SHA-256 and bounded seekable input required.");
        input.Position=0;
        if(!Convert.ToHexString(SHA256.HashData(input)).Equals(hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Approved fleet manifest SHA-256 mismatch.");
        input.Position=0;
        var manifest=JsonSerializer.Deserialize<FleetProfileManifest>(input,Codec.Json)
            ??throw new InvalidDataException("Missing fleet profile manifest.");
        Validate(manifest);
        return manifest;
    }

    public static FleetProfileTarget Select(FleetProfileManifest manifest,string target,string deviceHash,DateTimeOffset now)
    {
        Validate(manifest);
        if(manifest.CreatedUtc>now.AddMinutes(5)||manifest.CreatedUtc<now.AddHours(-24))
            throw new InvalidDataException("Fleet approval is outside the 24-hour pilot validity window.");
        var row=manifest.Targets.SingleOrDefault(r=>r.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(row is null||row.Status is not ("Ready" or "AlreadyMatched")||
            !WimReadiness.IsSha256(deviceHash)||!string.Equals(row.DeviceHash,deviceHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("No eligible plan bound to this local computer and device fingerprint.");
        return row;
    }
}
