namespace LenovoBiosManager.Core;

public sealed record FirmwareDiagnostic(string Name,string Status,string Detail);
public sealed record FirmwareReadinessReport(DateTimeOffset CapturedAt,FirmwareDiagnostic[] Checks)
{
    public string Status=>Checks.Any(c=>c.Status=="Blocked")?"Blocked":
        Checks.Any(c=>c.Status!="Observed")?"ReviewRequired":"DiagnosticsComplete";
    public string Scope=>"Read-only observations. No flash authorization, model-specific compatibility determination or guarantee of successful update.";
}
public static class FirmwareReadiness
{
    // Lenovo CDRT BIOS/UEFI Deployment Guide documents the WINUPTP
    // low-battery warning below 25%; package-specific requirements still apply.
    public const byte ThinkPadWarningThreshold=25;
    public static bool IsThinkPad(string? productName,string? systemFamily)
    {
        string identity=$"{productName} {systemFamily}";
        return identity.Contains("ThinkPad",StringComparison.OrdinalIgnoreCase)&&
            !identity.Contains("ThinkCentre",StringComparison.OrdinalIgnoreCase)&&
            !identity.Contains("ThinkStation",StringComparison.OrdinalIgnoreCase)&&
            !identity.Contains("IdeaPad",StringComparison.OrdinalIgnoreCase);
    }
    public static FirmwareDiagnostic Power(bool known,byte ac,byte batteryFlag,byte percentage,bool thinkPad=false)
    {
        if(!known||ac!=1)return new("Power","Blocked",ac==0&&known?
            "AC power disconnected.":"AC power status unavailable.");
        if(batteryFlag==128)return new("Power","Observed","AC online; Windows reports no system battery. Confirm stable power.");
        if(batteryFlag==255||(batteryFlag&~15)!=0||percentage>100)
            return new("Power","Blocked","Battery status unavailable or inconsistent.");
        if((batteryFlag&6)!=0)
            return new("Power","Blocked",$"AC online; battery {percentage}%. Windows reports a low or critical battery.");
        if(!thinkPad)
            return new("Power","Review",$"AC online; battery {percentage}%. Verify the exact Lenovo package battery requirement; no universal threshold assumed.");
        if(percentage<ThinkPadWarningThreshold)
            return new("Power","Blocked",$"AC online; battery {percentage}%. Below Lenovo WINUPTP's documented 25% warning threshold.");
        return new("Power","Observed",$"AC online; battery {percentage}%. Meets WINUPTP's warning threshold; stricter package requirements still apply.");
    }
    public static FirmwareDiagnostic Encryption(EncryptionReadiness volume)
    {
        if(!volume.Known||volume.ProtectionStatus is null or >1||volume.ConversionStatus is null or >5)
            return new("BitLocker","Blocked","System-volume encryption state unknown.");
        if(volume.ConversionStatus is >=2 and <=5)
            return new("BitLocker","Blocked","Encryption or decryption is in progress or paused.");
        if(volume.ProtectionStatus==1)
            return new("BitLocker","Review","Protection active. Verify recovery key availability and vendor/organization procedure; no protection changed.");
        if(volume.ConversionStatus==1)
            return new("BitLocker","Review","Encrypted volume with protection off. Verify suspended or disabled state and recovery procedure.");
        return new("BitLocker","Observed","Provider reports conversion status 0 and protection off. No key material retrieved.");
    }
    public static FirmwareDiagnostic Reboot(bool known,string[] indicators)=>
        !known?new("Pending restart","Blocked","Registry diagnostics incomplete."):
        indicators.Length>0?new("Pending restart","Blocked","Observed indicators: "+string.Join(", ",indicators)):
        new("Pending restart","Observed","No selected CBS, Windows Update or pending-file-rename indicators found. Not an exhaustive restart detector.");
}
