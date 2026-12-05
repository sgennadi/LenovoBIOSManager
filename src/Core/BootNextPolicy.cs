namespace LenovoBiosManager.Core;

public sealed record BootChangeResult(string Status,string Message,string? BackupPath=null);
public enum VolumeProtection { Unknown, Off, On }

public static class BootNextPolicy
{
    public static bool TryParseId(string text,out ushort id)
    {
        id=0;
        return text.Length==8 && text.StartsWith("Boot",StringComparison.OrdinalIgnoreCase) &&
            ushort.TryParse(text.AsSpan(4),System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture,out id);
    }

    public static string? ValidateSchedule(FirmwareBootInventory report,ushort target,
        VolumeProtection bitLocker,bool recoveryReady)
    {
        if(report.FirmwareType!="UEFI"||report.Access!="Read only"||report.Warnings.Length!=0)
            return "UEFI inventory incomplete or unavailable.";
        if(report.BootNext is not null) return "BootNext already exists; cancel explicitly before scheduling another.";
        if(report.SetupMode!=false || report.SecureBoot is null)
            return "Firmware security state unknown or Setup Mode enabled.";
        if(!report.BootOrder.Contains(target))return "Target is not an existing BootOrder entry.";
        var matches=report.Entries.Where(e=>e.Number==target).ToArray();
        if(matches.Length!=1||!matches[0].Valid||!matches[0].Active||matches[0].Hidden||
            (matches[0].Attributes & 0x1f00u)!=0 ||
            matches[0].PathKinds.Contains("Legacy BBS")||
            !matches[0].PathKinds.Any(k=>k is "IPv4" or "IPv6" or "URI" or "USB" or "USB class" or "USB WWID" or "Disk partition" or "CD/DVD" or "EFI file path"))
            return "Target is not an eligible active, visible boot option.";
        if(bitLocker==VolumeProtection.Unknown)return "BitLocker status unknown; scheduling blocked.";
        if(bitLocker==VolumeProtection.On&&!recoveryReady)return "BitLocker protection active; confirm that the recovery key is available.";
        return null;
    }

    public static string? ValidateCancel(ushort? actual,uint attrs,ushort expected)
    {
        if(actual is null)return "No BootNext is scheduled.";
        if(actual!=expected)return "BootNext changed; rescan and confirm the current identifier.";
        if(attrs!=7u)return "Unexpected UEFI variable attributes; cancellation blocked.";
        return null;
    }
}
