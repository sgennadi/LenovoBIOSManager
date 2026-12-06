namespace LenovoBiosManager.Core;

public static class FirmwareInstallPolicy
{
    public static bool PinsMatch(string expectedFile,string expectedSigner,string? file,string? signer)=>
        WimReadiness.IsSha256(expectedFile)&&WimReadiness.IsSha256(expectedSigner)&&
        string.Equals(expectedFile,file,StringComparison.OrdinalIgnoreCase)&&
        string.Equals(expectedSigner,signer,StringComparison.OrdinalIgnoreCase);

    public static string? BlockReason(FirmwareCatalogReport recorded,FirmwareCandidate selected,
        FirmwareCatalogReport fresh,FirmwareReadinessReport readiness,bool allowReviewedThinkPad=false)
    {
        try
        {
            if(recorded.MachineType!=fresh.MachineType||recorded.WindowsVersion!=fresh.WindowsVersion||
                recorded.InstalledBios!=fresh.InstalledBios||
                FirmwareDownloadPolicy.Select(recorded,selected.Id)!=selected||
                FirmwareDownloadPolicy.Select(fresh,selected.Id)!=selected)
                return "Local BIOS or selected catalog entry changed; download a new package.";
            _=FirmwareDownloadPolicy.PackageName(selected);
        }
        catch(Exception){return "Catalog incomplete, invalid or ambiguous.";}
        if(selected.Comparison!="Higher revision (review)"&&
            !(allowReviewedThinkPad&&selected.Comparison=="Review version"&&recorded.InstalledBios!=selected.Version))
            return "Launch pilot requires a higher revision hint in the same recognized image family. Other version formats require manual vendor review.";
        string[] required=["Hardware","Power","BitLocker","Pending restart","UEFI","Windows boot manager"];
        if(readiness.Checks.Length!=required.Length+1||
            required.Any(name=>readiness.Checks.Count(c=>c.Name==name&&c.Status=="Observed")!=1)||
            readiness.Checks.Count(c=>c.Name=="Vendor prerequisites"&&c.Status=="Review")!=1)
            return "Unresolved preflight observations. Launch pilot excludes encrypted/unknown OS volumes and incomplete diagnostics.";
        return null;
    }
}
