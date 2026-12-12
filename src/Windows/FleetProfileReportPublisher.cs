using System.Management;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FleetProfileDeliveryResult(string Status,string Message,int ExitCode,string? Target=null,
    int Delivered=0,int Pending=0,string? Observation=null);

public static class FleetProfileReportPublisher
{
    // Reporting only. No BIOS writes, remote process invocation, or ACL changes.
    public static FleetProfileDeliveryResult Publish(string manifestPath,string hash,string reportShare,string spool)
    {
        string? target=null,observation=null;int delivered=0,pending=0;bool durable=false;
        FleetProfileDeliveryResult Result(string status,string message,int code)=>new(status,message,code,target,delivered,pending,observation);
        try
        {
            if(!WmiProvider.IsAdministrator())return Result("Blocked","Already elevated administrator or SYSTEM required.",2);
            string share=FirmwareSharePolicy.ShareRoot(reportShare);
            FleetProfileManifest manifest;
            using(var input=File.OpenRead(manifestPath))manifest=FleetProfileDeployment.LoadApproved(input,hash);
            var identity=RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"));
            target=identity.Target;
            var row=manifest.Targets.SingleOrDefault(r=>r.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
            if(row is null)
            {
                if(manifest.Targets.Any(r=>string.Equals(r.DeviceHash,identity.DeviceHash,StringComparison.OrdinalIgnoreCase)))
                    return Result("Blocked","Device fingerprint belongs to another target name.",2);
                return Result("NotTargeted","No matching target; no spool or share access.",0);
            }
            if(row.Status is not ("Ready" or "AlreadyMatched")||
                !string.Equals(row.DeviceHash,identity.DeviceHash,StringComparison.OrdinalIgnoreCase))
                return Result("Blocked","No eligible device-bound profile.",2);
            string destination=FirmwareReportDelivery.DeviceFolder(share,target);
            spool=Path.GetFullPath(spool);
            string root=Path.GetPathRoot(spool)??"";
            if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0])||
                Path.TrimEndingDirectorySeparator(spool).Equals(Path.TrimEndingDirectorySeparator(root),StringComparison.OrdinalIgnoreCase))
                return Result("Blocked","Dedicated fixed local NTFS spool required.",2);
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                return Result("Blocked","Dedicated fixed local NTFS spool required.",2);
            BootPathTrust.RequireTrusted(spool);
            const string lockName="ProfileReporting.lock";
            string lockPath=Path.Combine(spool,lockName);
            if(File.Exists(lockPath))BootPathTrust.RequireTrusted(spool,lockName);
            using var spoolLock=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            if((File.GetAttributes(lockPath)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Redirected reporting lock.");
            var items=new DirectoryInfo(spool).EnumerateFiles("ProfilePending-*.json",SearchOption.TopDirectoryOnly)
                .Take(FirmwareReportDelivery.MaxPending+1).OrderBy(f=>f.Name,StringComparer.Ordinal).ToList();
            pending=items.Count;
            if(pending>FirmwareReportDelivery.MaxPending)
                return Result("ReviewRequired","Spool limit exceeded; existing reports preserved.",3);
            bool full=pending==FirmwareReportDelivery.MaxPending;
            void CheckIdentity()
            {
                if(RemoteBiosInventory.DeploymentIdentity(new ManagementScope(@"root\cimv2"))!=identity)
                    throw new InvalidDataException("Local device identity changed.");
            }
            if(!full)
            {
                var inventory=new WmiProvider().Scan();CheckIdentity();
                var report=FleetProfileObservations.Observe(manifest,hash,target,identity.DeviceHash,inventory,DateTimeOffset.UtcNow);
                observation=report.Status;
                string saved=FleetProfileReportDelivery.Save(spool,report,manifest,hash,DateTimeOffset.UtcNow,true);
                BootPathTrust.RequireTrusted(spool,Path.GetFileName(saved));durable=true;
                if(!items.Any(f=>f.FullName.Equals(saved,StringComparison.OrdinalIgnoreCase)))items.Add(new(saved));
                pending=items.Count;
            }
            RequireDirectory(share);RequireDirectory(destination);
            foreach(var item in items)
            {
                if(!FleetProfileReportDelivery.DeliverPending(item.FullName,destination,target,manifest,hash,
                    DateTimeOffset.UtcNow,()=>BootPathTrust.RequireTrusted(spool,item.Name),
                    ()=>{CheckIdentity();RequireDirectory(share);RequireDirectory(destination);}))continue;
                delivered++;pending--;
            }
            return full?Result("BacklogProcessed","Spool was full. No new observation; retry reporting. Other manifest reports retained.",3):
                Result("Published","Current manifest reports delivered. Other manifest reports, if any, retained.",0);
        }
        catch(Exception ex)
        {
            return Result(durable||pending>0?"DeliveryPending":"DeliveryIncomplete",
                "Reporting incomplete ("+ex.GetType().Name+"). Retry reporting only; pending files preserved where possible.",3);
        }
    }
    private static void RequireDirectory(string path)
    {
        var dir=new DirectoryInfo(path);
        if(!dir.Exists||(dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Existing non-reparse reporting directory required.");
    }
}
