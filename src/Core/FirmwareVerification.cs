using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LenovoBiosManager.Core;

public sealed record FirmwareBootObservation(string MachineType,string BiosVersion,string DeviceHash,
    DateTimeOffset LastBootUtc,DateTimeOffset ObservedUtc);

public sealed record FirmwareVerificationIntent(int Schema,string Mode,DateTimeOffset CreatedUtc,
    string PlanSha256,FirmwareSilentPlan Plan,FirmwareBootObservation Before);

public sealed record FirmwareVerificationReport(string Status,string Message,int ExitCode,
    string? MachineType=null,string? PreviousBios=null,string? TargetBios=null,string? CurrentBios=null,
    DateTimeOffset? PreviousBootUtc=null,DateTimeOffset? CurrentBootUtc=null,
    DateTimeOffset? ObservedUtc=null,int? VendorExitCode=null,string? ReportPath=null);

public static class FirmwareVerification
{
    private static readonly Regex ImageCode=new(
        @"(?<![A-Z0-9])[A-Z0-9]{3}(?:ET|KT)[0-9A-F]{2}[AW](?![A-Z0-9])",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public static string? DeviceFingerprint(string? uuid)
    {
        if(!Guid.TryParse(uuid,out var id)||id==Guid.Empty||
            id==new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff"))return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("LBM-SMBIOS-v1:"+id.ToString("D"))));
    }

    private static bool ValidVersion(string? text)=>text is {Length:>0 and <=512}&&
        !string.IsNullOrWhiteSpace(text)&&!text.Any(char.IsControl)&&
        !text.Trim().Equals("Unknown",StringComparison.OrdinalIgnoreCase);

    // Do not extract generic numbers or compare version ordering. A Lenovo
    // image identifier is accepted only when each string has exactly one
    // recognized full identifier, including its suffix.
    public static bool SameVersion(string? actual,string? expected)
    {
        if(!ValidVersion(actual)||!ValidVersion(expected))return false;
        string a=actual!.Trim().ToUpperInvariant(),b=expected!.Trim().ToUpperInvariant();
        if(a==b)return true;
        var x=ImageCode.Matches(a);var y=ImageCode.Matches(b);
        return x.Count==1&&y.Count==1&&x[0].Value==y[0].Value;
    }

    public static bool ValidObservation(FirmwareBootObservation? state)=>
        state is not null&&state.MachineType is {Length:4}&&
        FirmwareCatalog.MachineType(state.MachineType)==state.MachineType&&
        ValidVersion(state.BiosVersion)&&WimReadiness.IsSha256(state.DeviceHash)&&
        state.LastBootUtc> DateTimeOffset.UnixEpoch&&state.ObservedUtc>=state.LastBootUtc;

    public static string? ValidateBefore(FirmwareSilentPlan plan,FirmwareBootObservation before)
    {
        if(!ValidObservation(before)||before.MachineType!=plan.MachineType||
            before.BiosVersion!=plan.InstalledBios)
            return "Local boot/device observation does not match approved source BIOS.";
        if(!ValidVersion(plan.TargetVersion)||SameVersion(before.BiosVersion,plan.TargetVersion))
            return "Source and target BIOS cannot be distinguished reliably.";
        return null;
    }

    public static bool SamePlan(FirmwareSilentPlan a,FirmwareSilentPlan b)=>
        a with{Files=b.Files}==b&&FirmwareSilentPolicy.SameFiles(a.Files,b.Files);

    public static FirmwareVerificationReport Evaluate(FirmwareSilentPlan approved,string approvedHash,
        FirmwareVerificationIntent? intent,FirmwareBootObservation current,int? vendorExit=null)
    {
        FirmwareVerificationReport Report(string status,string message,int exitCode)=>
            new(status,message,exitCode,approved.MachineType,approved.InstalledBios,approved.TargetVersion,
                current.BiosVersion,intent?.Before?.LastBootUtc,current.LastBootUtc,current.ObservedUtc,vendorExit);
        try
        {
            FirmwareSilentPolicy.Validate(approved);
            if(intent is null||intent.Schema!=2||intent.Mode!="Silent"||intent.Plan is null||
                !WimReadiness.IsSha256(approvedHash)||!string.Equals(intent.PlanSha256,approvedHash,StringComparison.OrdinalIgnoreCase))
                return Report("Blocked","Missing or unsupported device-bound silent launch journal.",2);
            FirmwareSilentPolicy.Validate(intent.Plan);
            if(!SamePlan(approved,intent.Plan)||intent.Before is null||
                ValidateBefore(approved,intent.Before) is not null||
                intent.CreatedUtc<intent.Before.ObservedUtc||
                intent.CreatedUtc-intent.Before.ObservedUtc>TimeSpan.FromMinutes(5))
                return Report("Blocked","Launch journal or original observation does not match the approved plan.",2);
            if(!ValidObservation(current)||current.MachineType!=approved.MachineType||
                !string.Equals(current.DeviceHash,intent.Before.DeviceHash,StringComparison.OrdinalIgnoreCase)||
                current.ObservedUtc<intent.CreatedUtc)
                return Report("Blocked","Current machine identity, BIOS or clock observation unavailable or changed.",2);
            if(current.LastBootUtc==intent.Before.LastBootUtc)
                return Report("AwaitingRestartOrReview","No subsequent Windows boot was observed. Do not infer installation success or request a reboot from this report.",3);
            if(current.LastBootUtc<intent.Before.LastBootUtc||current.LastBootUtc<=intent.CreatedUtc)
                return Report("Blocked","Boot timestamps are inconsistent; restart cannot be established.",2);
            if(SameVersion(current.BiosVersion,approved.TargetVersion))
                return Report("TargetVersionObserved","Expected BIOS version observed on the same device after a later Windows boot. This does not prove package causality or all firmware components updated.",0);
            if(SameVersion(current.BiosVersion,approved.InstalledBios))
                return Report("SourceVersionStillPresent","A later Windows boot is observed but the source BIOS remains. Review the Lenovo updater log; do not retry automatically.",4);
            return Report("TargetVersionNotObserved","A later Windows boot is observed, but the expected BIOS version was not confirmed. Review the actual version and vendor log.",4);
        }
        catch(Exception)
        {
            return Report("Blocked","Invalid verification plan or journal; no installer started.",2);
        }
    }
}
