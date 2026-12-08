using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareReportDeliveryResult(string Status,string Message,int ExitCode,string? Target=null,
    int Delivered=0,int Pending=0,FirmwareWaveResultReport? Report=null);

public static class FirmwareReportPublisher
{
    // Reporting only. No firmware execution, service installation, credentials or ACL changes.
    public static FirmwareReportDeliveryResult Publish(string jobPath,string jobHash,string manifestHash,string reportShare,string spool)
    {
        string? target=null;int delivered=0,pending=0;bool durable=false;
        FirmwareWaveResultReport? report=null;
        FirmwareReportDeliveryResult Result(string status,string message,int code)=>new(status,message,code,target,delivered,pending,report);
        try
        {
            if(!WmiProvider.IsAdministrator())
                return Result("Blocked","Already elevated administrator or SYSTEM required.",2);
            if(!WimReadiness.IsSha256(manifestHash))
                return Result("Blocked","Independently approved manifest digest required.",2);
            string share=FirmwareSharePolicy.ShareRoot(reportShare);
            var job=FirmwareWaveJobs.LoadForReporting(jobPath,jobHash,DateTimeOffset.UtcNow);
            var local=RemoteBiosInventory.ReadLocalFirmwareDevice();target=local.Target;
            if(!DirectoryInventoryPolicy.ValidFqdn(target)||local.Status is "Unavailable" or "IdentityMismatch")
                return Result("Blocked","Verified local domain identity required.",2);
            var expected=job.Queue.Targets.SingleOrDefault(t=>t.Wave==job.Wave&&
                t.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
            if(expected is null)return Result("NotTargeted","Outside reporting wave; no share access.",0);
            if(local.Status!="Complete"||!FirmwareVerification.ValidObservation(local.Boot)||
                !string.Equals(local.Boot!.DeviceHash,expected.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
                local.Model!=expected.Model||local.MachineType!=job.Queue.MachineType||
                local.WindowsVersion!=job.Queue.WindowsVersion)
                return Result("Blocked","Local identity differs from the reporting job.",2);
            string folder=FirmwareReportDelivery.DeviceFolder(share,target!);
            spool=Path.GetFullPath(spool);
            string root=Path.GetPathRoot(spool)??"";
            if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0])||
                Path.TrimEndingDirectorySeparator(spool).Equals(Path.TrimEndingDirectorySeparator(root),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Dedicated fixed local NTFS spool required.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Dedicated fixed local NTFS spool required.");
            BootPathTrust.RequireTrusted(spool);
            const string lockName="Reporting.lock";
            string lockPath=Path.Combine(spool,lockName);
            if(File.Exists(lockPath))BootPathTrust.RequireTrusted(spool,lockName);
            using var spoolLock=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            // Do not remove the persistent lock file.
            if((File.GetAttributes(lockPath)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Redirected reporting lock.");
            var items=new DirectoryInfo(spool).EnumerateFiles("Pending-*.json",SearchOption.TopDirectoryOnly)
                .Take(FirmwareReportDelivery.MaxPending+1).OrderBy(f=>f.Name,StringComparer.Ordinal).ToList();
            pending=items.Count;
            if(items.Count>FirmwareReportDelivery.MaxPending)
                return Result("ReviewRequired","Spool exceeds its bounded limit. Inspect existing pending files; none removed.",3);
            bool full=items.Count==FirmwareReportDelivery.MaxPending;
            if(!full)
            {
                report=FirmwareWaveResultClient.Read(jobHash,job.Queue.Package.Sha256,manifestHash);
                if(!string.Equals(report.Target,target,StringComparison.OrdinalIgnoreCase)||
                    !FirmwareReportDelivery.MatchesJob(report,job,jobHash)||
                    !string.Equals(report.ManifestSha256,manifestHash,StringComparison.OrdinalIgnoreCase))
                    return Result("Blocked","Report differs from the reviewed job.",2);
                byte[] bytes=FirmwareReportDelivery.Encode(report,DateTimeOffset.UtcNow);
                string saved=FirmwareReportDelivery.PublishBytes(spool,bytes,true);
                BootPathTrust.RequireTrusted(spool,Path.GetFileName(saved));durable=true;
                if(!items.Any(f=>f.FullName.Equals(saved,StringComparison.OrdinalIgnoreCase)))items.Add(new(saved));
                pending=items.Count;
            }
            RequireDirectory(share);RequireDirectory(folder);
            int skipped=0;
            foreach(var item in items)
            {
                BootPathTrust.RequireTrusted(spool,item.Name);
                byte[] bytes=FirmwareReportDelivery.ReadBytes(item.FullName);
                if(item.Name!=FirmwareReportDelivery.FileName(FirmwareReportDelivery.Digest(bytes),true))
                    throw new InvalidDataException("Pending filename digest mismatch; preserved.");
                var queued=FirmwareReportDelivery.Decode(bytes,DateTimeOffset.UtcNow);
                if(!string.Equals(queued.JobSha256,jobHash,StringComparison.OrdinalIgnoreCase)||
                    !string.Equals(queued.ManifestSha256,manifestHash,StringComparison.OrdinalIgnoreCase))
                {skipped++;continue;}
                if(!string.Equals(queued.Target,target,StringComparison.OrdinalIgnoreCase)||
                    !FirmwareReportDelivery.MatchesJob(queued,job,jobHash))
                    throw new InvalidDataException("Pending report differs from reviewed job or local device; preserved.");
                // Re-check identity before every transmission; never redirect queued
                // bytes to a different computer's folder.
                var fresh=RemoteBiosInventory.ReadLocalFirmwareDevice();
                if(fresh.Status!="Complete"||fresh.Target!=local.Target||fresh.Model!=local.Model||
                    fresh.WindowsVersion!=local.WindowsVersion||fresh.MachineType!=local.MachineType||
                    !FirmwareVerification.ValidObservation(fresh.Boot)||
                    !string.Equals(fresh.Boot!.DeviceHash,expected.Before.DeviceHash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Device identity changed during reporting; preserved.");
                RequireDirectory(share);RequireDirectory(folder);
                FirmwareReportDelivery.PublishBytes(folder,bytes);
                // Only remove the local pending entry after exact remote readback.
                BootPathTrust.RequireTrusted(spool,item.Name);
                if(!FirmwareReportDelivery.ReadBytes(item.FullName).AsSpan().SequenceEqual(bytes))
                    throw new InvalidDataException("Pending bytes changed; preserved.");
                File.Delete(item.FullName);delivered++;pending--;
            }
            if(full)return Result("BacklogProcessed","Spool was full; no new observation captured. Run reporting again. Other jobs retained.",3);
            return Result("Published",skipped==0?"Report delivered; inspect Report.Status for the observation.":
                "Current job reports delivered; other job/manifest reports retained in spool.",0);
        }
        catch(Exception ex)
        {
            return Result(durable||pending>0?"DeliveryPending":"DeliveryIncomplete",
                "Report delivery incomplete ("+ex.GetType().Name+"). Existing pending files are preserved where possible; retry reporting only.",3);
        }
    }

    private static void RequireDirectory(string path)
    {
        var dir=new DirectoryInfo(path);
        if(!dir.Exists||(dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Existing non-reparse reporting directory required.");
    }
}
