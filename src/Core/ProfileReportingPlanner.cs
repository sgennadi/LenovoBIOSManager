using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record ProfileReportingPlan(int Schema,DateTimeOffset CreatedUtc,DateTimeOffset TaskEndUtc,
    string Controller,string Domain,string ManifestSha256,string ReportShare,string ClientExe,
    string ClientManifest,string ClientSpool,string TaskName,string ClientArguments,
    FirmwareReportingFolder[] Folders,string TaskXml);

public static class ProfileReportingPlanner
{
    public static string[] Targets(FleetProfileManifest manifest)
    {
        FleetProfileDeployment.Validate(manifest);
        var targets=manifest.Targets.Where(r=>r.Status is "Ready" or "AlreadyMatched")
            .Select(r=>r.Target.ToLowerInvariant()).OrderBy(t=>t,StringComparer.Ordinal).ToArray();
        if(targets.Length is <1 or >200||targets.Any(t=>!FirmwareSilentPolicy.ValidRelativePath(t)))
            throw new InvalidDataException("A bounded eligible reporting roster is required.");
        return targets;
    }

    public static ProfileReportingPlan Create(FleetProfileManifest manifest,string hash,string controller,
        string domain,IEnumerable<FirmwareReportingAccount> accounts,string share,string exe,string localManifest,
        string spool,DateTimeOffset now)
    {
        var targets=Targets(manifest);
        if(manifest.CreatedUtc>now.AddMinutes(5)||!WimReadiness.IsSha256(hash))
            throw new InvalidDataException("Reviewed manifest and valid capture time required.");
        var roster=accounts.Take(targets.Length+1).ToArray();
        if(roster.Length!=targets.Length||roster.Any(a=>a is null||!FirmwareReportingPlanner.ValidComputerSid(a.Sid))||
            roster.Select(a=>a.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=targets.Length)
            throw new InvalidDataException("Exactly one computer account per reporting target required.");
        var map=roster.ToDictionary(a=>a.Target,StringComparer.OrdinalIgnoreCase);
        share=FirmwareSharePolicy.ShareRoot(share);
        var folders=targets.Select(t=>new FirmwareReportingFolder(t,map.TryGetValue(t,out var account)?account.Sid:
            throw new InvalidDataException("Missing target account."),t,FirmwareReportDelivery.DeviceFolder(share,t))).ToArray();
        exe=FirmwareReportingPlanner.ClientPath(exe,"LenovoBIOSManager.Cli.exe");
        localManifest=FirmwareReportingPlanner.ClientPath(localManifest);
        spool=FirmwareReportingPlanner.ClientPath(spool);
        string pin=hash.ToUpperInvariant(),name=TaskName(pin);
        string args=Arguments(localManifest,pin,share,spool);
        var end=now.AddHours(72);
        var plan=new ProfileReportingPlan(1,now,end,controller.ToLowerInvariant(),domain.ToLowerInvariant(),pin,
            share,exe,localManifest,spool,name,args,folders,
            FirmwareReportingPlanner.BuildXml(name,exe,args,now.AddMinutes(5),end));
        Validate(plan,now);return plan;
    }

    private static string TaskName(string pin)=>"LenovoBIOS-ProfileReport-"+pin[..24];
    private static string Arguments(string manifest,string hash,string share,string spool)=>
        "fleet-profile-publish \""+manifest+"\" "+hash+" \""+share+"\" \""+spool+"\" --silent";

    public static void Validate(ProfileReportingPlan plan,DateTimeOffset now)
    {
        if(plan.Schema!=1||plan.CreatedUtc==default||plan.CreatedUtc>now||
            plan.TaskEndUtc!=plan.CreatedUtc.AddHours(72)||now>=plan.TaskEndUtc||
            !WimReadiness.IsSha256(plan.ManifestSha256)||plan.ManifestSha256!=plan.ManifestSha256.ToUpperInvariant()||
            !DirectoryInventoryPolicy.InDomain(plan.Controller,plan.Domain)||
            plan.ReportShare!=FirmwareSharePolicy.ShareRoot(plan.ReportShare)||
            !DirectoryInventoryPolicy.InDomain(Server(plan),plan.Domain)||
            plan.Folders is null||plan.Folders.Length is <1 or >200)
            throw new InvalidDataException("Invalid, expired or cross-domain reporting plan.");
        if(plan.Folders.Any(f=>f is null||!DirectoryInventoryPolicy.InDomain(f.Target,plan.Domain)||
                f.Target!=f.Target.ToLowerInvariant()||!FirmwareReportingPlanner.ValidComputerSid(f.ComputerSid)||
                f.FolderName!=f.Target||f.UncPath!=FirmwareReportDelivery.DeviceFolder(plan.ReportShare,f.Target))||
            plan.Folders.Select(f=>f.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Folders.Length||
            plan.Folders.Select(f=>f.ComputerSid).Distinct(StringComparer.Ordinal).Count()!=plan.Folders.Length||
            plan.Folders.Select(f=>f.ComputerSid[..f.ComputerSid.LastIndexOf('-')]).Distinct(StringComparer.Ordinal).Count()!=1)
            throw new InvalidDataException("Invalid, duplicate or ambiguous reporting folder identity.");
        _=RebuildCore(plan);
    }

    private static FirmwareClientSetupSpec RebuildCore(ProfileReportingPlan plan)
    {
        string exe=FirmwareReportingPlanner.ClientPath(plan.ClientExe,"LenovoBIOSManager.Cli.exe");
        string manifest=FirmwareReportingPlanner.ClientPath(plan.ClientManifest);
        string spool=FirmwareReportingPlanner.ClientPath(plan.ClientSpool);
        string binary=exe[..exe.LastIndexOf('\\')];
        if(!manifest.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||
            FirmwareClientSetupPolicy.Within(binary,manifest)||FirmwareClientSetupPolicy.Within(binary,spool)||
            FirmwareClientSetupPolicy.Within(spool,binary)||FirmwareClientSetupPolicy.Within(spool,manifest)||
            FirmwareClientSetupPolicy.Within(manifest,spool)||FirmwareClientSetupPolicy.Within(manifest,binary))
            throw new InvalidDataException("Separate dedicated binary, manifest and spool paths required.");
        string name=TaskName(plan.ManifestSha256),args=Arguments(manifest,plan.ManifestSha256,plan.ReportShare,spool);
        string xml=FirmwareReportingPlanner.BuildXml(name,exe,args,plan.CreatedUtc.AddMinutes(5),plan.TaskEndUtc);
        if(plan.ClientExe!=exe||plan.ClientManifest!=manifest||plan.ClientSpool!=spool||
            plan.TaskName!=name||plan.ClientArguments!=args||plan.TaskXml!=xml)
            throw new InvalidDataException("Only the exact reconstructed profile reporting task is allowed.");
        return new(name,exe,manifest,spool,args,xml);
    }

    public static FirmwareClientSetupSpec Rebuild(ProfileReportingPlan plan,DateTimeOffset now)
    {Validate(plan,now);return RebuildCore(plan);}

    public static string Server(ProfileReportingPlan plan)=>FirmwareSharePolicy.ShareRoot(plan.ReportShare)[2..].Split('\\')[0];
    public static string ShareName(ProfileReportingPlan plan)=>FirmwareSharePolicy.ShareRoot(plan.ReportShare)[2..].Split('\\')[1];

    public static string Destination(string parent,ProfileReportingPlan plan)
    {
        string result=FirmwareReportingPlanner.ClientPath(parent)+"\\"+ShareName(plan);
        if(result.Length>240)throw new InvalidDataException("Destination path too long.");
        return result;
    }

    public static bool AccountsMatch(ProfileReportingPlan plan,IEnumerable<FirmwareReportingAccount> current)
    {
        var rows=current.Take(plan.Folders.Length+1).ToArray();
        return rows.Length==plan.Folders.Length&&plan.Folders.All(f=>rows.Count(a=>a is not null&&
            string.Equals(a.Target,f.Target,StringComparison.OrdinalIgnoreCase)&&a.Sid==f.ComputerSid)==1);
    }

    public static FirmwareReportingFolder? Select(ProfileReportingPlan plan,FleetProfileManifest manifest,
        string target,string deviceHash)
    {
        var roster=Targets(manifest);
        if(!roster.SequenceEqual(plan.Folders.Select(f=>f.Target).OrderBy(t=>t,StringComparer.Ordinal)))
            throw new InvalidDataException("Reporting roster differs from pinned manifest.");
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||!WimReadiness.IsSha256(deviceHash))
            throw new InvalidDataException("Verified local device identity required.");
        var folder=plan.Folders.SingleOrDefault(f=>f.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(folder is null)
        {
            if(manifest.Targets.Any(r=>string.Equals(r.DeviceHash,deviceHash,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Device fingerprint belongs to another target.");
            return null;
        }
        var row=manifest.Targets.Single(r=>r.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(!string.Equals(row.DeviceHash,deviceHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Local device fingerprint changed.");
        return folder;
    }

    public static ProfileReportingPlan Load(string path,string hash,DateTimeOffset now)
    {
        if(!WimReadiness.IsSha256(hash))throw new ArgumentException("Independently approved plan SHA-256 required.");
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >2*1024*1024)throw new InvalidDataException("Invalid reporting plan size.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
        if(input.ReadByte()!=-1||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Reporting plan digest mismatch.");
        var plan=JsonSerializer.Deserialize<ProfileReportingPlan>(bytes,Codec.Json)??throw new InvalidDataException("Empty reporting plan.");
        Validate(plan,now);return plan;
    }

    public static string Export(string folder,ProfileReportingPlan plan,DateTimeOffset now)
    {
        Validate(plan,now);
        var dir=new DirectoryInfo(folder);
        if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0||dir.EnumerateFileSystemInfos().Any())
            throw new InvalidDataException("Existing empty dedicated export folder required.");
        void Write(string file,byte[] bytes)
        {
            using var stream=new FileStream(Path.Combine(dir.FullName,file),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(bytes);stream.Flush(true);
        }
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(plan,Codec.Json),xml=Encoding.UTF8.GetBytes(plan.TaskXml);
        string pin=Convert.ToHexString(SHA256.HashData(json));
        Write("ProfileReportingTask.xml",xml);Write("ProfileReportingPlan.json",json);
        Write("SHA256SUMS.txt",Encoding.UTF8.GetBytes(pin+"  ProfileReportingPlan.json\n"+
            Convert.ToHexString(SHA256.HashData(xml))+"  ProfileReportingTask.xml\n"));
        return pin;
    }
}
