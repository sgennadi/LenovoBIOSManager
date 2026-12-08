using System.Security.Cryptography;
using System.Text;

namespace LenovoBiosManager.Core;

public sealed record FirmwareClientSetupSpec(string TaskName,string Executable,string JobPath,string Spool,string Arguments,string TaskXml);

public static class FirmwareClientSetupPolicy
{
    // Never register arbitrary imported XML or arbitrary executable arguments.
    public static FirmwareClientSetupSpec Rebuild(FirmwareReportingPlan plan,DateTimeOffset now)
    {
        FirmwareReportingInfrastructurePolicy.Validate(plan,now);
        string exe=FirmwareReportingPlanner.ClientPath(plan.ClientExe,"LenovoBIOSManager.Cli.exe");
        if(plan.ClientArguments is null||plan.ClientArguments.Length>1500)
            throw new InvalidDataException("Invalid reporting task arguments.");
        var parts=plan.ClientArguments.Split('"');
        string j=plan.JobSha256.ToUpperInvariant(),m=plan.ManifestSha256.ToUpperInvariant();
        if(parts.Length!=7||parts[0]!="firmware-publish-result "||parts[2]!=" "+j+" "+m+" "||
            parts[3]!=plan.ReportShare||parts[4]!=" "||parts[6]!=" --silent")
            throw new InvalidDataException("Only the fixed reporting command is permitted.");
        string job=FirmwareReportingPlanner.ClientPath(parts[1]);
        string spool=FirmwareReportingPlanner.ClientPath(parts[5]);
        if(!job.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||Within(spool,job)||Within(spool,exe)||
            Within(exe[..exe.LastIndexOf('\\')],spool)||Within(exe[..exe.LastIndexOf('\\')],job)||
            Within(job,spool))
            throw new InvalidDataException("Use separate binary, job and dedicated spool paths.");
        string args="firmware-publish-result \""+job+"\" "+j+" "+m+" \""+plan.ReportShare+"\" \""+spool+"\" --silent";
        string name="LenovoBIOS-Report-"+Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(j+m)))[..24];
        string xml=FirmwareReportingPlanner.BuildXml(name,exe,args,plan.CreatedUtc.AddMinutes(5),plan.TaskEndUtc);
        if(plan.TaskName!=name||plan.ClientExe!=exe||plan.ClientArguments!=args||plan.TaskXml!=xml)
            throw new InvalidDataException("Reporting task differs from the generated fixed template.");
        return new(name,exe,job,spool,args,xml);
    }

    public static bool Within(string parent,string child)=>
        child.Equals(parent,StringComparison.OrdinalIgnoreCase)||
        child.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase);

    public static FirmwareQueueTarget? Select(FirmwareReportingPlan plan,FirmwareWaveJob job,FleetFirmwareDevice local)
    {
        var roster=job.Queue.Targets.Where(t=>t.Wave==job.Wave).ToArray();
        if(job.Wave!=plan.Wave||plan.ReportShare.Equals(job.ShareRoot,StringComparison.OrdinalIgnoreCase)||
            roster.Length!=plan.Folders.Length||roster.Any(t=>t.Before.BiosVersion!=plan.SourceBios||
                plan.Folders.Count(f=>f.Target==t.Target)!=1))
            throw new InvalidDataException("Reporting plan and pinned job roster differ.");
        if(!DirectoryInventoryPolicy.ValidFqdn(local.Target)||local.Status is "Unavailable" or "IdentityMismatch")
            throw new InvalidDataException("Verified local domain identity required.");
        var target=roster.SingleOrDefault(t=>t.Target.Equals(local.Target,StringComparison.OrdinalIgnoreCase));
        if(target is null)return null;
        if(local.Status!="Complete"||local.Model!=target.Model||local.MachineType!=job.Queue.MachineType||
            local.WindowsVersion!=job.Queue.WindowsVersion||!FirmwareVerification.ValidObservation(local.Boot)||
            !string.Equals(local.Boot!.DeviceHash,target.Before.DeviceHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Current hardware or OS differs from reviewed device.");
        // A completed update or later boot does not prevent reporting.
        return target;
    }
}
