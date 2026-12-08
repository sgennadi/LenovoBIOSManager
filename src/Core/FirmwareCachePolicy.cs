namespace LenovoBiosManager.Core;

public sealed record FirmwareCacheEntry(int Schema,string Sha256,string CertificateSha256,FirmwareCandidate Candidate);

public static class FirmwareCachePolicy
{
    public static FirmwareCacheEntry Create(FirmwareCatalogReport catalog,string packageId,string sha256,string certificateSha256)
    {
        if(!WimReadiness.IsSha256(sha256)||!WimReadiness.IsSha256(certificateSha256))
            throw new ArgumentException("Independently trusted package and signer-certificate SHA-256 pins are required.");
        var candidate=FirmwareDownloadPolicy.Select(catalog,packageId);
        _=FirmwareDownloadPolicy.PackageName(candidate);
        return new(1,sha256.ToUpperInvariant(),certificateSha256.ToUpperInvariant(),candidate with{Comparison=""});
    }

    public static bool SamePackage(FirmwareCandidate preview,FirmwareCandidate fresh)=>
        (preview with{Comparison=""})==(fresh with{Comparison=""});

    public static bool Matches(FirmwareCacheEntry? stored,FirmwareCacheEntry expected)=>stored is not null&&stored==expected;

    public static bool SignatureMatches(FirmwareCacheEntry expected,string? status,string? sha256,bool? hashMatches,string? certificateSha256)=>
        status=="TrustedSignature"&&hashMatches==true&&
        string.Equals(expected.Sha256,sha256,StringComparison.OrdinalIgnoreCase)&&
        string.Equals(expected.CertificateSha256,certificateSha256,StringComparison.OrdinalIgnoreCase);
}
