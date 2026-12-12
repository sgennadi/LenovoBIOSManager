using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record FleetManifestExport(string Path,string Sha256,int ReadyCount,int AlreadyMatchedCount,int BlockedCount);
public sealed record FleetProfileTarget(string Target,string Status,string Message,string? DeviceHash=null,
    SmartProfilePlan? Plan=null,string? SvpInterface=null,uint? SvpState=null);
public sealed record FleetProfileManifest(int Schema,DateTimeOffset CreatedUtc,SmartProfile Profile,FleetProfileTarget[] Targets)
{
    public int ReadyCount=>Targets.Count(t=>t.Status=="Ready");
    public int AlreadyMatchedCount=>Targets.Count(t=>t.Status=="AlreadyMatched");
    public int BlockedCount=>Targets.Length-ReadyCount-AlreadyMatchedCount;
    public int ExitCode=>BlockedCount==0?0:3;
}
public enum FleetProfileAuthorization { PasswordFree, ExistingSvp, AutoDetect }

public sealed record FleetProfileDispatchDecision(string Status,string Message,int ExitCode);

public static class FleetProfileDeployment
{
    // Auto detection is read-only and never attempts a password or weakens
    // the existing per-device protection policy.
    public static FleetProfileTarget Prepare(string target,string deviceHash,SmartProfile profile,
        Inventory inventory,Func<string,string[]> selections,FleetProfileAuthorization authorization)
    {
        if(authorization==FleetProfileAuthorization.PasswordFree)
            return Prepare(target,deviceHash,profile,inventory,selections,false);
        if(authorization==FleetProfileAuthorization.ExistingSvp)
            return Prepare(target,deviceHash,profile,inventory,selections,true);
        if(authorization!=FleetProfileAuthorization.AutoDetect)
            return new(target,"Blocked","Unsupported authorization selection.");
        if(inventory.PasswordState==0)
            return Prepare(target,deviceHash,profile,inventory,selections,false);
        if(AuthenticatedSettings.Inspect(inventory).Eligible)
            return Prepare(target,deviceHash,profile,inventory,selections,true);
        return new(target,"Blocked","BIOS protection unknown or not supported for automatic profile planning.");
    }

    public static FleetProfileTarget Prepare(string target,string deviceHash,SmartProfile profile,
        Inventory inventory,Func<string,string[]> selections,bool withSvp=false)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||!WimReadiness.IsSha256(deviceHash))
            return new(target,"Blocked","Target identity unavailable.");
        SmartProfiles.Validate(profile);
        var capability=withSvp?AuthenticatedSettings.Inspect(inventory):null;
        if(!inventory.IsLenovo||inventory.Warnings.Length!=0||
            (withSvp?capability?.Eligible!=true:inventory.PasswordState!=0)||
            inventory.Settings.Length==0||
            !string.Equals(profile.SourceModel,inventory.Model,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(profile.SourceBios,inventory.BiosVersion,StringComparison.OrdinalIgnoreCase)||
            profile.SourceModel.Equals("Unknown",StringComparison.OrdinalIgnoreCase)||
            profile.SourceBios.Equals("Unknown",StringComparison.OrdinalIgnoreCase)||
            profile.Settings.Any(s=>inventory.Settings.Count(x=>x.Name.Equals(s.Name,StringComparison.OrdinalIgnoreCase))!=1))
            return new(target,"Blocked","Incomplete, protected, ambiguous or incompatible Lenovo inventory.");
        var plan=SmartProfiles.Plan(profile,inventory,selections,withSvp);
        var reason=ProfileApplyPolicy.BlockReason(profile,plan);
        return reason is not null?new(target,"Blocked",reason,deviceHash,plan):
            new(target,plan.AllMatched?"AlreadyMatched":"Ready",
                "Read-only plan; no write attempted. A fresh local validation is required.",deviceHash,plan,
                capability?.Mode,withSvp?inventory.PasswordState:null);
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
        var manifest=new FleetProfileManifest(rows.Any(r=>r.SvpInterface is not null)?2:1,DateTimeOffset.UtcNow,profile,rows);
        Validate(manifest);
        return manifest;
    }

    public static void Validate(FleetProfileManifest manifest)
    {
        if(manifest.Schema is not (1 or 2)||manifest.CreatedUtc==default||manifest.Profile is null||manifest.Targets is null||
            manifest.Targets.Length is <1 or >RemoteBatchInventory.MaxTargets||
            manifest.Targets.Any(r=>r is null||!DirectoryInventoryPolicy.ValidFqdn(r.Target)||
                r.Status is not ("Ready" or "AlreadyMatched" or "Blocked" or "NotStarted"))||
            manifest.Targets.Select(r=>r.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=manifest.Targets.Length)
            throw new InvalidDataException("Invalid fleet manifest or target list.");
        SmartProfiles.Validate(manifest.Profile);
        var eligible=manifest.Targets.Where(r=>r.Status is "Ready" or "AlreadyMatched").ToArray();
        if(eligible.Any(r=>!WimReadiness.IsSha256(r.DeviceHash)||r.Plan is null||
                !ValidAuthorization(manifest.Schema,r)||r.Plan.Rows is null||r.Plan.Rows.Any(x=>x is null)||
                ProfileApplyPolicy.BlockReason(manifest.Profile,r.Plan) is not null||
                r.Plan.AllMatched!=(r.Status=="AlreadyMatched"))||
            eligible.Select(r=>r.DeviceHash).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=eligible.Length)
            throw new InvalidDataException("Invalid eligible target plan or duplicate device fingerprint.");
    }

    private static bool ValidAuthorization(int schema,FleetProfileTarget row)
    {
        if(row.Plan?.AuthorizationMode=="PasswordFree")
            return row.SvpInterface is null&&row.SvpState is null;
        return schema==2&&row.Plan?.AuthorizationMode=="ExistingSVP"&&
            row.SvpInterface is ("Opcode" or "Legacy")&&row.SvpState is uint mask&&
            (mask&2u)!=0&&(mask&~67u)==0;
    }

    public static bool SameAuthorization(FleetProfileTarget approved,FleetProfileTarget current)=>
        approved.Plan?.AuthorizationMode==current.Plan?.AuthorizationMode&&
        approved.SvpInterface==current.SvpInterface&&approved.SvpState==current.SvpState;

    // Bounded, single ASCII password from an explicit trusted local producer.
    // A newline must be followed by EOF. No trimming, echo or diagnostics
    // containing the supplied input. The returned managed string is transient.
    public static string ReadSvp(TextReader input,AuthenticatedSettingCapability capability)
    {
        char[] buffer=new char[64];int count=0;
        try
        {
            while(true)
            {
                int value=input.Read();
                if(value==-1)break;
                if(value=='\r')
                {
                    if(input.Read()!='\n'||input.Read()!=-1)
                        throw new InvalidDataException("Expected one SVP line and EOF.");
                    break;
                }
                if(value=='\n')
                {
                    if(input.Read()!=-1)throw new InvalidDataException("Expected one SVP line and EOF.");
                    break;
                }
                if(count==buffer.Length||value<33||value>126)
                    throw new InvalidDataException("Unsupported SVP input format.");
                buffer[count++]=(char)value;
            }
            string password=new(buffer,0,count);
            if(!AuthenticatedSettings.SafePassword(capability,password))
                throw new InvalidDataException("Unsupported SVP input format.");
            return password;
        }
        finally{Array.Clear(buffer);}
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
        byte[] bytes=new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        if(input.ReadByte()!=-1||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Approved fleet manifest SHA-256 mismatch.");
        var manifest=JsonSerializer.Deserialize<FleetProfileManifest>(bytes,Codec.Json)
            ??throw new InvalidDataException("Missing fleet profile manifest.");
        Validate(manifest);
        return manifest;
    }

    // Routing is not authorization to write. The normal local Apply path
    // independently reloads the pinned manifest and revalidates live firmware.
    public static FleetProfileDispatchDecision Dispatch(FleetProfileManifest manifest,string target,string deviceHash,DateTimeOffset now)
    {
        Validate(manifest);
        if(manifest.CreatedUtc>now.AddMinutes(5)||manifest.CreatedUtc<now.AddHours(-24))
            return new("Blocked","Fleet approval is outside the 24-hour pilot validity window.",2);
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||!WimReadiness.IsSha256(deviceHash))
            return new("Blocked","Local device identity unavailable.",2);
        var row=manifest.Targets.SingleOrDefault(r=>r.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(row is null)
        {
            if(manifest.Targets.Any(r=>string.Equals(r.DeviceHash,deviceHash,StringComparison.OrdinalIgnoreCase)))
                return new("Blocked","Device fingerprint belongs to another target name in this manifest.",2);
            return new("NotTargeted","This computer has no row in the approved manifest. No write.",0);
        }
        if(row.Status is not ("Ready" or "AlreadyMatched")||
            !string.Equals(row.DeviceHash,deviceHash,StringComparison.OrdinalIgnoreCase))
            return new("Blocked","No eligible plan matches this computer and device fingerprint.",2);
        if(row.Plan?.AuthorizationMode=="ExistingSVP")
            return new("SvpRequired","Use the explicit local fleet-profile-apply --stdin workflow with a trusted secret producer. No automatic password attempt.",3);
        return new("EligibleForLocalValidation","Password-free row matched. Live plan and pre-write validation are still required.",0);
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
