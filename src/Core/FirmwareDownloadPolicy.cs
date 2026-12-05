namespace LenovoBiosManager.Core;

public static class FirmwareDownloadPolicy
{
    public const long MaxPackageBytes=2L*1024*1024*1024;
    public static FirmwareCandidate Select(FirmwareCatalogReport catalog,string id)
    {
        if(catalog.Status!="ReviewCandidates"||catalog.Warnings.Length!=0||
            catalog.MachineType.Length!=4||catalog.WindowsVersion is not ("10" or "11")||
            catalog.CatalogUrl!=FirmwareCatalog.CatalogUri(catalog.MachineType,catalog.WindowsVersion).AbsoluteUri)
            throw new InvalidDataException("A complete official local catalog is required.");
        if(string.IsNullOrWhiteSpace(id)||id.Length>256||id.Any(char.IsControl))
            throw new ArgumentException("Specify an exact package identifier.");
        var rows=catalog.Candidates.Where(c=>c.Id.Equals(id,StringComparison.Ordinal)).ToArray();
        if(rows.Length!=1)throw new InvalidDataException("Package missing or ambiguous in current catalog.");
        var row=rows[0];
        if(!Uri.TryCreate(row.InstallerUrl,UriKind.Absolute,out var uri)||!FirmwareCatalog.OfficialFile(uri,".exe")||
            !Uri.TryCreate(row.DescriptorUrl,UriKind.Absolute,out var desc)||!FirmwareCatalog.OfficialFile(desc,".xml"))
            throw new InvalidDataException("Non-official package or descriptor URL.");
        return row;
    }
    public static bool SameCandidate(FirmwareCandidate approved,FirmwareCandidate fresh)=>
        approved==fresh;
    public static DownloadSource Source(FirmwareCandidate candidate,string expectedSha256)
    {
        if(!Uri.TryCreate(candidate.InstallerUrl,UriKind.Absolute,out var uri)||
            !FirmwareCatalog.OfficialFile(uri,".exe"))
            throw new InvalidDataException("Official Lenovo HTTPS EXE required.");
        return MediaDownload.Source(candidate.InstallerUrl,expectedSha256,"BIOS package",MaxPackageBytes,false);
    }
}
