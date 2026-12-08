using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareWaveExecutionResult(string Status,string Message,int ExitCode,string? Target=null,
    int? Wave=null,string? JobSha256=null,string? ManifestSha256=null,string? AttemptPath=null,FirmwareSilentResult? Installer=null)
{
    public string Scope=>"Explicit approved local silent execution. Vendor exit is not proof of completed flash.";
}

public static class FirmwareWaveExecutionClient
{
    internal static string RequireAttemptParent()
    {
        string common=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if(string.IsNullOrWhiteSpace(common))throw new InvalidDataException("ProgramData unavailable.");
        string parent=Path.GetFullPath(Path.Combine(common,"LenovoBIOSManager","FirmwareAttempts"));
        string root=Path.GetPathRoot(parent)??"";
        if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
            throw new InvalidDataException("Fixed local drive required for attempt journal.");
        var drive=new DriveInfo(root);
        if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Protected local NTFS journal required.");
        BootPathTrust.RequireTrusted(parent);
        return parent;
    }

    public static FirmwareWaveExecutionResult Run(string jobPath,string jobHash,string packageFolder,string manifestHash)
    {
        FirmwareWaveJob? job=null;string? target=null,attempt=null;
        bool reserved=false;
        FirmwareSilentResult? installer=null;
        FirmwareWaveExecutionResult Report(string status,string message,int code)=>
            new(status,message,code,target,job?.Wave,jobHash,manifestHash,attempt,installer);
        try
        {
            if(!WmiProvider.IsAdministrator())return Report("Blocked","Already elevated administrator or SYSTEM required.",2);
            if(!WimReadiness.IsSha256(manifestHash))
                return Report("Blocked","Independently approved Silent.json SHA-256 required.",2);
            job=FirmwareWaveJobs.Load(jobPath,jobHash,DateTimeOffset.UtcNow);
            var local=RemoteBiosInventory.ReadLocalFirmwareDevice();target=local.Target;
            var selected=FirmwareWaveJobs.Select(job,local,DateTimeOffset.UtcNow);
            if(selected.Status=="NotTargeted")return Report("NotTargeted",selected.Message,0);
            if(selected.Status!="SelectedForStaging"||selected.Target is null)
                return Report("Blocked",selected.Message,2);
            if(local.Boot!.LastBootUtc!=selected.Target.Before.LastBootUtc)
                return Report("Blocked","Windows boot changed since the queue snapshot. Refresh the queue before execution.",2);

            string parent=RequireAttemptParent();
            string name=FirmwareWaveExecution.AttemptName(selected.Target.Before.DeviceHash,job.Queue.Package.Sha256);
            attempt=Path.Combine(parent,name);
            if(File.Exists(attempt)||Directory.Exists(attempt))
                return Report("PreviousAttempt","Previous attempt exists for this device and exact package; verify results, never retry automatically.",3);

            string? Guard(FirmwareSilentPlan plan,FirmwareReviewManifest review,FirmwareBootObservation before)
            {
                // Executed inside existing global BIOS/boot mutexes, after
                // approved manifest, payload and live prerequisites are checked.
                var fresh=RemoteBiosInventory.ReadLocalFirmwareDevice();
                if(!string.Equals(fresh.Target,target,StringComparison.OrdinalIgnoreCase))
                    return "Local domain identity changed before execution.";
                var reason=FirmwareWaveExecution.BlockReason(job,fresh,before,plan,review.Catalog,review.Selected,DateTimeOffset.UtcNow);
                if(reason is not null)return reason;
                BootPathTrust.RequireTrusted(parent);
                using(var output=new FileStream(attempt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    reserved=true; // a partial reservation must block replay
                    JsonSerializer.Serialize(output,new{Schema=1,CreatedUtc=DateTimeOffset.UtcNow,
                        Target=target,job.Wave,JobSha256=jobHash.ToUpperInvariant(),ManifestSha256=manifestHash.ToUpperInvariant(),
                        PackageSha256=job.Queue.Package.Sha256,Before=before,
                        PackageFolder=Path.GetFullPath(packageFolder),Note="Execution reservation, not proof of launch or success."},Codec.Json);
                    output.Flush(true);
                }
                BootPathTrust.RequireTrusted(parent,name);
                FirmwareWaveJobs.Validate(job,DateTimeOffset.UtcNow);
                return null;
            }

            installer=FirmwareSilentInstaller.RunGuarded(packageFolder,manifestHash,Guard);
            var report=reserved&&installer.Status=="Blocked"?
                Report("ReviewRequired","Attempt reserved, but installer blocked. Inspect the journal before further action.",3):
                Report(installer.Status,installer.Message,installer.ExitCode);
            if(reserved)
            {
                string outcome=Path.Combine(parent,Path.GetFileNameWithoutExtension(name)+"-Outcome.json");
                using var output=new FileStream(outcome,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,report,Codec.Json);output.Flush(true);
            }
            return report;
        }
        catch(Exception ex)
        {
            return Report(reserved?"ReviewRequired":"Blocked",
                ex.GetType().Name+": "+(reserved?"Attempt reserved; inspect existing installer and journal before any further action.":
                "Validation or journal prerequisite failed; no firmware action authorized."),reserved?3:2);
        }
    }
}
