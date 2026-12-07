using System.Security.Cryptography;
using System.Diagnostics;

namespace LenovoBiosManager.Core;

public static class FirmwareSharePolicy
{
    // Explicit ordinary FQDN share root, no device paths, mapped drives,
    // admin shares, subpaths, URL syntax or embedded credentials.
    public static string ShareRoot(string? value)
    {
        if(value is null||value.Length>340||!value.StartsWith(@"\\",StringComparison.Ordinal))
            throw new ArgumentException("Explicit UNC share root required.");
        var parts=value[2..].Split('\\');
        if(parts.Length!=2||!DirectoryInventoryPolicy.ValidFqdn(parts[0])||
            parts[1].Length is <1 or >80||
            !parts[1].All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-')||
            !FirmwareSilentPolicy.ValidRelativePath(parts[1])||
            parts[1].Equals("IPC",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use an explicit FQDN and dedicated ordinary share name.");
        return @"\\"+parts[0].ToLowerInvariant()+"\\"+parts[1];
    }

    public static string PackagePath(string shareRoot,FirmwareCacheEntry entry)
    {
        if(!WimReadiness.IsSha256(entry.Sha256)||!WimReadiness.IsSha256(entry.CertificateSha256)||entry.Schema!=1)
            throw new InvalidDataException("Invalid cache identity.");
        return ShareRoot(shareRoot)+"\\"+entry.Sha256.ToUpperInvariant()+"\\"+
            FirmwareDownloadPolicy.PackageName(entry.Candidate);
    }

    // Read exactly the observed bounded length and verify the independently
    // approved digest before any local file can be published.
    public static async Task<VerifiedDownload> CopyAsync(Stream input,Stream output,long length,string expectedSha256,
        IProgress<TransferProgress>? progress,CancellationToken token)
    {
        if(length<=0||length>FirmwareDownloadPolicy.MaxPackageBytes||!WimReadiness.IsSha256(expectedSha256))
            throw new InvalidDataException("Invalid shared package size or digest.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromHours(2));
        var ct=deadline.Token;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[1024*1024];long copied=0;
        var timer=Stopwatch.StartNew();
        progress?.Report(new("Copying shared BIOS package",0,length));
        while(copied<length)
        {
            ct.ThrowIfCancellationRequested();
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            int n=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-copied)),idle.Token).ConfigureAwait(false);
            if(n==0)throw new EndOfStreamException("Shared package truncated.");
            hash.AppendData(buffer,0,n);
            await output.WriteAsync(buffer.AsMemory(0,n),ct).ConfigureAwait(false);
            copied+=n;
            if(timer.ElapsedMilliseconds>=250||copied==length)
            {progress?.Report(new("Copying shared BIOS package",copied,length));timer.Restart();}
        }
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            if(await input.ReadAsync(buffer.AsMemory(0,1),idle.Token).ConfigureAwait(false)!=0)
                throw new InvalidDataException("Shared package grew during copy.");
        }
        string digest=Convert.ToHexString(hash.GetHashAndReset());
        if(!digest.Equals(expectedSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Shared BIOS package SHA-256 mismatch.");
        await output.FlushAsync(ct).ConfigureAwait(false);
        return new(copied,digest);
    }
}
