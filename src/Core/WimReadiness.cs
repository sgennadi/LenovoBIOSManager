namespace LenovoBiosManager.Core;

public sealed record PreparedWimManifest(int Schema,string State,Guid LoaderId,Guid RamdiskId,
    string Wim,string Sdi,string OfflineStore,string WimSha256,string SdiSha256);
public sealed record BcdBootState(bool Known,Guid? DefaultEntry,Guid[] DisplayOrder,
    Guid[] BootSequence,bool PersistBootSequence,string[] Warnings);
public sealed record EncryptionReadiness(bool Known,uint? ProtectionStatus,uint? ConversionStatus,
    string Note)
{
    public bool FullyDecrypted => Known && ProtectionStatus==0 && ConversionStatus==0;
}
public sealed record ReadinessCheck(string Name,bool Passed,string Detail);
public sealed record WimReadinessReport(ReadinessCheck[] Checks)
{
    public bool PreliminaryReady=>Checks.Length>0&&Checks.All(c=>c.Passed);
    public string Scope=>"Read-only preflight. Does not establish image authenticity, successful boot, or permission to modify live BCD.";
}
public static class WimReadiness
{
    public static bool IsSha256(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigit);
    public static bool ValidManifest(PreparedWimManifest m)=>
        m.Schema==1&&m.State=="OfflinePrepared"&&m.LoaderId!=Guid.Empty&&m.RamdiskId!=Guid.Empty&&
        m.LoaderId!=m.RamdiskId&&m.Wim=="boot.wim"&&m.Sdi=="boot.sdi"&&m.OfflineStore=="Offline.bcd"&&
        IsSha256(m.WimSha256)&&IsSha256(m.SdiSha256);
    // Conservative preview heuristic, not a Windows minimum requirement.
    public static ulong SuggestedRam(long wimBytes,long sdiBytes)
    {
        if(wimBytes<=0||wimBytes>8L*1024*1024*1024||sdiBytes<=0||sdiBytes>128L*1024*1024)
            throw new ArgumentOutOfRangeException(nameof(wimBytes),"Invalid image size.");
        const ulong GiB=1024UL*1024*1024;
        return Math.Max(4*GiB,(ulong)wimBytes+(ulong)sdiBytes+2*GiB);
    }
    public static string? BcdBlockReason(BcdBootState bcd)
    {
        if(!bcd.Known||bcd.Warnings.Length!=0)return "BCD state unknown or incomplete.";
        if(bcd.DefaultEntry is null||bcd.DefaultEntry==Guid.Empty)return "No valid default boot entry.";
        if(bcd.DisplayOrder.Length==0||!bcd.DisplayOrder.Contains(bcd.DefaultEntry.Value))
            return "Default entry not in the reported display order.";
        if(bcd.BootSequence.Length>0)return "A one-time Windows boot sequence already exists.";
        if(bcd.PersistBootSequence)return "Persistent boot sequence enabled.";
        return null;
    }
    public static string? FirmwareBlockReason(FirmwareBootInventory boot)
    {
        if(boot.FirmwareType!="UEFI"||boot.Access!="Read only"||boot.Warnings.Length>0||
            boot.SetupMode!=false||boot.SecureBoot is null)return "UEFI or security state is incomplete.";
        if(boot.BootNext is not null)return "A firmware BootNext is already scheduled.";
        return null;
    }
}
