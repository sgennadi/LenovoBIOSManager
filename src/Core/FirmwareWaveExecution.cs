namespace LenovoBiosManager.Core;

// Staging alone is not flash authorization. Both independently reviewed
// job and silent manifest are required for the guarded local workflow.
public static class FirmwareWaveExecution
{
    public static string? BlockReason(FirmwareWaveJob job,FleetFirmwareDevice local,FirmwareBootObservation before,
        FirmwareSilentPlan plan,FirmwareCatalogReport reviewedCatalog,FirmwareCandidate reviewedCandidate,DateTimeOffset now)
    {
        try
        {
            var selection=FirmwareWaveJobs.Select(job,local,now);
            if(selection.Status!="SelectedForStaging"||selection.Target is not { } target)
                return "Local device does not match the selected wave and original BIOS.";
            FirmwareSilentPolicy.Validate(plan);
            if(!FirmwareVerification.ValidObservation(before)||!FirmwareVerification.ValidObservation(local.Boot)||
                !string.Equals(before.DeviceHash,target.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(local.Boot!.DeviceHash,before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
                before.MachineType!=job.Queue.MachineType||before.BiosVersion!=target.Before.BiosVersion||
                before.LastBootUtc!=target.Before.LastBootUtc||local.Boot.LastBootUtc!=before.LastBootUtc||
                before.ObservedUtc<job.CreatedUtc||before.ObservedUtc>now||
                now-before.ObservedUtc>TimeSpan.FromMinutes(2))
                return "Device or Windows boot changed since queue planning; refresh the queue before execution.";
            var package=job.Queue.Package;
            if(plan.MachineType!=job.Queue.MachineType||plan.InstalledBios!=target.Before.BiosVersion||
                plan.PackageId!=package.Candidate.Id||plan.TargetVersion!=package.Candidate.Version||
                reviewedCatalog.MachineType!=job.Queue.MachineType||reviewedCatalog.WindowsVersion!=job.Queue.WindowsVersion||
                reviewedCatalog.InstalledBios!=target.Before.BiosVersion||
                !FirmwareInstallPolicy.PinsMatch(package.Sha256,package.CertificateSha256,plan.PackageSha256,plan.SignerSha256)||
                !FirmwareCachePolicy.SamePackage(reviewedCandidate,package.Candidate))
                return "Approved local silent plan does not match the wave's exact reviewed package and source BIOS.";
            var reviewed=FirmwareCachePolicy.Create(reviewedCatalog,plan.PackageId,plan.PackageSha256,plan.SignerSha256);
            if(!FirmwareCachePolicy.Matches(reviewed,package)||
                FirmwareVerification.ValidateBefore(plan,before) is not null)
                return "Reviewed catalog or pre-launch observation is inconsistent.";
            return null;
        }
        catch(Exception){return "Invalid or expired job, manifest or local observation.";}
    }

    // Independent of the job hash, manifest revision and package directory.
    public static string AttemptName(string deviceHash,string packageSha256)
    {
        if(!WimReadiness.IsSha256(deviceHash)||!WimReadiness.IsSha256(packageSha256))
            throw new ArgumentException("Valid device and package digests required.");
        return "Attempt-"+deviceHash.ToUpperInvariant()+"-"+packageSha256.ToUpperInvariant()+".json";
    }
}
