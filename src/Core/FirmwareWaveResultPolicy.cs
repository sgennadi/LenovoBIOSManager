namespace LenovoBiosManager.Core;

public sealed record FirmwareWaveAttempt(int Schema,DateTimeOffset CreatedUtc,string Target,int Wave,
    string JobSha256,string ManifestSha256,string PackageSha256,FirmwareBootObservation Before,string PackageFolder);

public static class FirmwareWaveResultPolicy
{
    public static string? ReservationBlockReason(FirmwareWaveAttempt? attempt,FleetFirmwareDevice local,
        string jobSha256,string packageSha256,string manifestSha256,DateTimeOffset now)
    {
        if(!WimReadiness.IsSha256(jobSha256)||!WimReadiness.IsSha256(packageSha256)||!WimReadiness.IsSha256(manifestSha256)||
            attempt is null||attempt.Schema!=1||attempt.Wave is <1 or >200||
            !DirectoryInventoryPolicy.ValidFqdn(attempt.Target)||!FirmwareVerification.ValidObservation(attempt.Before)||
            string.IsNullOrWhiteSpace(attempt.PackageFolder)||attempt.PackageFolder.Length>32767||
            attempt.PackageFolder.Any(char.IsControl)||
            !string.Equals(attempt.JobSha256,jobSha256,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(attempt.PackageSha256,packageSha256,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(attempt.ManifestSha256,manifestSha256,StringComparison.OrdinalIgnoreCase)||
            attempt.CreatedUtc<attempt.Before.ObservedUtc||attempt.CreatedUtc>now||
            attempt.CreatedUtc-attempt.Before.ObservedUtc>TimeSpan.FromMinutes(5))
            return "Reservation is incomplete or differs from the supplied reviewed digests.";
        if(local.Status!="Complete"||!FirmwareVerification.ValidObservation(local.Boot)||
            !string.Equals(local.Target,attempt.Target,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(local.Boot!.DeviceHash,attempt.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
            local.MachineType!=attempt.Before.MachineType||local.Boot.MachineType!=local.MachineType||
            local.Boot.BiosVersion!=local.BiosVersion||local.Boot.ObservedUtc<attempt.CreatedUtc||
            local.Boot.ObservedUtc>now||local.Boot.LastBootUtc<attempt.Before.LastBootUtc)
            return "Current device identity or boot observation does not match the reservation.";
        return null;
    }

    public static string? LaunchBlockReason(FirmwareWaveAttempt attempt,FirmwareSilentPlan plan,
        FirmwareVerificationIntent intent,FirmwareBootObservation current)
    {
        if(!FirmwareVerification.ValidObservation(attempt.Before)||!FirmwareVerification.ValidObservation(intent.Before)||
            !FirmwareVerification.ValidObservation(current)||intent.Schema!=2||intent.Mode!="Silent"||
            !string.Equals(intent.PlanSha256,attempt.ManifestSha256,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(plan.PackageSha256,attempt.PackageSha256,StringComparison.OrdinalIgnoreCase)||
            plan.MachineType!=attempt.Before.MachineType||plan.InstalledBios!=attempt.Before.BiosVersion||
            intent.Before.MachineType!=attempt.Before.MachineType||intent.Before.BiosVersion!=attempt.Before.BiosVersion||
            !string.Equals(intent.Before.DeviceHash,attempt.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(current.DeviceHash,attempt.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
            intent.Before.LastBootUtc!=attempt.Before.LastBootUtc||
            intent.Before.ObservedUtc<attempt.CreatedUtc||
            intent.CreatedUtc<intent.Before.ObservedUtc||intent.CreatedUtc-attempt.CreatedUtc>TimeSpan.FromMinutes(5))
            return "Launch journal does not correspond to the recorded wave reservation.";
        return null;
    }
}
