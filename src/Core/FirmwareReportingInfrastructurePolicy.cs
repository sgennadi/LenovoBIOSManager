using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

// A pinned reviewed plan is input only. The native provider must re-resolve
// every AD account and independently verify the destination server.
public static class FirmwareReportingInfrastructurePolicy
{
    public static FirmwareReportingPlan Load(string path,string digest,DateTimeOffset now)
    {
        if(!WimReadiness.IsSha256(digest))throw new ArgumentException("Independently reviewed reporting plan SHA-256 required.");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <=0 or >2*1024*1024)throw new InvalidDataException("Invalid reporting plan size.");
        byte[] data=new byte[(int)stream.Length];stream.ReadExactly(data);
        if(stream.ReadByte()!=-1||!Convert.ToHexString(SHA256.HashData(data)).Equals(digest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Reporting plan digest mismatch.");
        var plan=JsonSerializer.Deserialize<FirmwareReportingPlan>(data,Codec.Json)??throw new InvalidDataException("Empty reporting plan.");
        Validate(plan,now);return plan;
    }

    public static void Validate(FirmwareReportingPlan plan,DateTimeOffset now)
    {
        if(plan.Schema!=1||plan.CreatedUtc>now||plan.TaskEndUtc!=plan.CreatedUtc.AddHours(72)||now>=plan.TaskEndUtc||
            !DirectoryInventoryPolicy.InDomain(plan.Controller,plan.Domain)||
            !WimReadiness.IsSha256(plan.JobSha256)||!WimReadiness.IsSha256(plan.ManifestSha256)||
            plan.Wave is <1 or >200||plan.Folders is null||plan.Folders.Length is <1 or >50||
            plan.ReportShare!=FirmwareSharePolicy.ShareRoot(plan.ReportShare)||
            !DirectoryInventoryPolicy.InDomain(Server(plan),plan.Domain))
            throw new InvalidDataException("Invalid, expired or cross-domain infrastructure plan.");
        if(plan.Folders.Any(f=>f is null||!DirectoryInventoryPolicy.InDomain(f.Target,plan.Domain)||
                f.Target!=f.Target.ToLowerInvariant()||!FirmwareReportingPlanner.ValidComputerSid(f.ComputerSid)||
                f.FolderName!=f.Target||f.UncPath!=FirmwareReportDelivery.DeviceFolder(plan.ReportShare,f.Target))||
            plan.Folders.Select(f=>f.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Folders.Length||
            plan.Folders.Select(f=>f.ComputerSid).Distinct(StringComparer.Ordinal).Count()!=plan.Folders.Length||
            plan.Folders.Select(f=>f.ComputerSid[..f.ComputerSid.LastIndexOf('-')]).Distinct(StringComparer.Ordinal).Count()!=1)
            throw new InvalidDataException("Invalid, duplicate or ambiguous folder identity.");
    }

    public static string Server(FirmwareReportingPlan plan)=>FirmwareSharePolicy.ShareRoot(plan.ReportShare)[2..].Split('\\')[0];
    public static string ShareName(FirmwareReportingPlan plan)=>FirmwareSharePolicy.ShareRoot(plan.ReportShare)[2..].Split('\\')[1];

    public static bool AccountsMatch(FirmwareReportingPlan plan,IEnumerable<FirmwareReportingAccount> current)
    {
        var accounts=current.Take(plan.Folders.Length+1).ToArray();
        return accounts.Length==plan.Folders.Length&&plan.Folders.All(f=>
            accounts.Count(a=>a is not null&&a.Target.Equals(f.Target,StringComparison.OrdinalIgnoreCase)&&
                a.Sid==f.ComputerSid)==1);
    }

    public static string Destination(string existingParent,FirmwareReportingPlan plan)
    {
        string parent=FirmwareReportingPlanner.ClientPath(existingParent);
        string name=ShareName(plan);
        if(!FirmwareSilentPolicy.ValidRelativePath(name))throw new InvalidDataException("Invalid share folder name.");
        string result=parent+"\\"+name;
        if(result.Length>240)throw new InvalidDataException("Destination path too long.");
        return result;
    }
}
