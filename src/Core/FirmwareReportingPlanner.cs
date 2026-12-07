using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace LenovoBiosManager.Core;

public sealed record FirmwareReportingAccount(string Target,string Sid);
public sealed record FirmwareReportingFolder(string Target,string ComputerSid,string FolderName,string UncPath);
public sealed record FirmwareReportingPlan(int Schema,DateTimeOffset CreatedUtc,DateTimeOffset TaskEndUtc,
    string Controller,string Domain,string JobSha256,string ManifestSha256,string ReportShare,
    int Wave,string SourceBios,string TaskName,string ClientExe,string ClientArguments,
    FirmwareReportingFolder[] Folders,string TaskXml)
{
    public string Scope=>"Review-only reporting infrastructure plan; no task registration, ACL or AD change, or firmware execution.";
}

public static class FirmwareReportingPlanner
{
    public static bool ValidComputerSid(string? sid)
    {
        if(sid is not {Length:>0 and <=80})return false;
        var p=sid.Split('-');
        return p.Length==8&&p[0]=="S"&&p[1]=="1"&&p[2]=="5"&&p[3]=="21"&&
            p.Skip(4).All(x=>uint.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out uint n)&&
                n.ToString(CultureInfo.InvariantCulture)==x)&&
            uint.Parse(p[7],CultureInfo.InvariantCulture)>=1000;
    }

    // Deliberately restrict exported task actions to unambiguous literal
    // Windows local paths, independent of the planner's host OS.
    public static string ClientPath(string? path,string? expectedFile=null)
    {
        if(path is not {Length:>=4 and <=240}||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
            !FirmwareSilentPolicy.ValidRelativePath(path[3..].Replace('\\','/'))||
            path.Contains('/')||path.Split('\\').Skip(1).Any(p=>p.StartsWith(' '))||
            (expectedFile is not null&&!path.Split('\\')[^1].Equals(expectedFile,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Use a literal absolute local Windows path with the required file name; no variables, UNC, ADS or traversal.");
        return char.ToUpperInvariant(path[0])+path[1..];
    }

    public static FirmwareSilentPlan ReadManifest(string path,string sha256)
    {
        if(!WimReadiness.IsSha256(sha256))throw new ArgumentException("Independently approved manifest SHA-256 required.");
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >8*1024*1024)throw new InvalidDataException("Invalid manifest size.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
        if(input.ReadByte()!=-1||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Manifest bytes differ from approved digest.");
        var plan=JsonSerializer.Deserialize<FirmwareSilentPlan>(bytes,Codec.Json)??throw new InvalidDataException("Empty manifest.");
        FirmwareSilentPolicy.Validate(plan);return plan;
    }

    public static FirmwareReportingPlan Create(FirmwareWaveJob job,string jobSha,FirmwareSilentPlan manifest,string manifestSha,
        string controller,string domain,IEnumerable<FirmwareReportingAccount> accounts,string reportShare,
        string clientExe,string clientJob,string clientSpool,DateTimeOffset now)
    {
        FirmwareWaveJobs.Validate(job,job.CreatedUtc);
        FirmwareSilentPolicy.Validate(manifest);
        if(job.CreatedUtc>now||!WimReadiness.IsSha256(jobSha)||!WimReadiness.IsSha256(manifestSha)||
            !DirectoryInventoryPolicy.InDomain(controller,domain))
            throw new InvalidDataException("Valid historical job, approved pins and authenticated domain required.");
        var targets=job.Queue.Targets.Where(t=>t.Wave==job.Wave).ToArray();
        if(targets.Length is <1 or >50||targets.Any(t=>!DirectoryInventoryPolicy.InDomain(t.Target,domain)||
                !FirmwareSilentPolicy.ValidRelativePath(t.Target))||
            targets.Any(t=>t.Before.BiosVersion!=manifest.InstalledBios)||
            manifest.MachineType!=job.Queue.MachineType||manifest.PackageId!=job.Queue.Package.Candidate.Id||
            manifest.TargetVersion!=job.Queue.Package.Candidate.Version||
            !FirmwareInstallPolicy.PinsMatch(job.Queue.Package.Sha256,job.Queue.Package.CertificateSha256,
                manifest.PackageSha256,manifest.SignerSha256))
            throw new InvalidDataException("The entire wave must belong to the authenticated domain and one exact source BIOS/approved package manifest.");
        var resolved=accounts.Take(targets.Length+1).ToArray();
        if(resolved.Length!=targets.Length||resolved.Any(a=>a is null||!DirectoryInventoryPolicy.InDomain(a.Target,domain)||
                !ValidComputerSid(a.Sid))||
            resolved.Select(a=>a.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=resolved.Length||
            resolved.Select(a=>a.Sid).Distinct(StringComparer.Ordinal).Count()!=resolved.Length||
            resolved.Select(a=>a.Sid[..a.Sid.LastIndexOf('-')]).Distinct(StringComparer.Ordinal).Count()!=1)
            throw new InvalidDataException("Exactly one unique current domain computer SID per selected target required.");
        var map=resolved.ToDictionary(a=>a.Target,StringComparer.OrdinalIgnoreCase);
        string share=FirmwareSharePolicy.ShareRoot(reportShare);
        if(share.Equals(job.ShareRoot,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use a report share separate from the firmware package cache.");
        var folders=targets.Select(t=>new FirmwareReportingFolder(t.Target,
            map.TryGetValue(t.Target,out var account)?account.Sid:throw new InvalidDataException("Missing exact target account."),
            t.Target.ToLowerInvariant(),FirmwareReportDelivery.DeviceFolder(share,t.Target))).ToArray();
        clientExe=ClientPath(clientExe,"LenovoBIOSManager.Cli.exe");
        clientJob=ClientPath(clientJob);
        clientSpool=ClientPath(clientSpool);
        if(!clientJob.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||
            clientSpool.Equals(clientJob,StringComparison.OrdinalIgnoreCase)||
            clientSpool.Equals(clientExe,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Specify a local job JSON and a dedicated spool directory.");
        string j=jobSha.ToUpperInvariant(),m=manifestSha.ToUpperInvariant();
        // Each value has been restricted so a simple quoted Windows argument
        // cannot terminate its quote or inject another argument.
        string Quote(string value)=>"\""+value+"\"";
        string arguments="firmware-publish-result "+Quote(clientJob)+" "+j+" "+m+" "+Quote(share)+" "+Quote(clientSpool)+" --silent";
        string name="LenovoBIOS-Report-"+Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(j+m)))[..24];
        var end=now.AddHours(72);
        string xml=BuildXml(name,clientExe,arguments,now.AddMinutes(5),end);
        return new(1,now,end,controller.ToLowerInvariant(),domain.ToLowerInvariant(),j,m,share,
            job.Wave,manifest.InstalledBios,name,clientExe,arguments,folders,xml);
    }

    internal static string BuildXml(string name,string exe,string args,DateTimeOffset start,DateTimeOffset end)
    {
        XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string key,object value)=>new(ns+key,value);
        string Date(DateTimeOffset value)=>value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture);
        var task=new XElement(ns+"Task",new XAttribute("version","1.2"),
            new XElement(ns+"RegistrationInfo",E("Description","Lenovo BIOS Manager: report collection only, no firmware execution"),E("URI","\\"+name)),
            new XElement(ns+"Triggers",
                new XElement(ns+"BootTrigger",E("EndBoundary",Date(end)),E("Enabled","true"),E("Delay","PT2M")),
                new XElement(ns+"TimeTrigger",E("StartBoundary",Date(start)),E("EndBoundary",Date(end)),E("Enabled","true"),
                    new XElement(ns+"Repetition",E("Interval","PT2H"),E("Duration","P3D"),E("StopAtDurationEnd","false")))),
            new XElement(ns+"Principals",new XElement(ns+"Principal",new XAttribute("id","ReportingSystem"),
                E("UserId","S-1-5-18"),E("RunLevel","HighestAvailable"))),
            new XElement(ns+"Settings",E("MultipleInstancesPolicy","IgnoreNew"),E("DisallowStartIfOnBatteries","false"),
                E("StopIfGoingOnBatteries","false"),E("StartWhenAvailable","true"),E("Enabled","true"),E("ExecutionTimeLimit","PT15M")),
            new XElement(ns+"Actions",new XAttribute("Context","ReportingSystem"),
                new XElement(ns+"Exec",E("Command",exe),E("Arguments",args))));
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"+task.ToString();
    }

    // New files only; an incomplete export is not a ready bundle.
    public static void Export(string existingDirectory,FirmwareReportingPlan plan)
    {
        string folder=Path.GetFullPath(existingDirectory);
        var info=new DirectoryInfo(folder);
        if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Existing dedicated export directory required.");
        if(info.EnumerateFileSystemInfos().Any())throw new IOException("Export directory must be empty.");
        void Write(string file,byte[] bytes)
        {
            using var stream=new FileStream(Path.Combine(folder,file),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(bytes);stream.Flush(true);
        }
        Write("ReportingTask.xml",Encoding.UTF8.GetBytes(plan.TaskXml));
        Write("ReportingPlan.json",JsonSerializer.SerializeToUtf8Bytes(plan,Codec.Json));
        // Last file identifies a complete bundle and the exact two artifacts.
        Write("SHA256SUMS.txt",Encoding.UTF8.GetBytes(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plan.TaskXml)))+"  ReportingTask.xml\n"+
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan,Codec.Json)))+"  ReportingPlan.json\n"));
    }
}
