using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareCacheResult(string Status,string Message,string? PackagePath=null,
    FirmwareCacheEntry? Entry=null,FirmwareSignatureReport? Signature=null,string? InstalledBios=null,string? Comparison=null);

// Dedicated administrator-controlled local NTFS cache. Never executes a package.
public static class FirmwarePackageCache
{
    private const int ManifestLimit=128*1024;

    public static Task<FirmwareCacheResult> StageFromShareAsync(string machineType,string windowsVersion,
        string packageId,string sha256,string certificateSha256,string shareRoot,string cacheDirectory,
        IProgress<TransferProgress>? progress=null,CancellationToken token=default)=>
        PrepareAsync(machineType,windowsVersion,packageId,sha256,certificateSha256,cacheDirectory,
            progress,token,shareRoot:shareRoot);
    public static Task<FirmwareCacheResult> InspectLocalAsync(string machineType,string windowsVersion,
        string packageId,string sha256,string certificateSha256,string cacheDirectory,CancellationToken token=default)=>
        PrepareAsync(machineType,windowsVersion,packageId,sha256,certificateSha256,cacheDirectory,
            token:token,verifyOnly:true);

    public static async Task<FirmwareCacheResult> PrepareAsync(string machineType,string windowsVersion,
        string packageId,string sha256,string certificateSha256,string cacheDirectory,
        IProgress<TransferProgress>? progress=null,CancellationToken token=default,FirmwareCandidate? preview=null,string? shareRoot=null,bool verifyOnly=false)
    {
        string? stage=null,partial=null,stagedExe=null,manifest=null;
        bool createdStage=false;
        FirmwareCacheResult result;
        try
        {
            if(!WimReadiness.IsSha256(sha256)||!WimReadiness.IsSha256(certificateSha256))
                throw new ArgumentException("Independently trusted package and signer-certificate SHA-256 pins are required.");
            if(machineType.Length!=4||FirmwareCatalog.MachineType(machineType)!=machineType)
                throw new ArgumentException("Canonical four-character Lenovo machine type required.");
            _=FirmwareCatalog.CatalogUri(machineType,windowsVersion);
            if(verifyOnly&&shareRoot is not null)throw new ArgumentException("Local inspection cannot use a share.");
            if(shareRoot is not null)shareRoot=FirmwareSharePolicy.ShareRoot(shareRoot);
            cacheDirectory=Path.GetFullPath(cacheDirectory);
            string root=Path.GetPathRoot(cacheDirectory)??throw new InvalidDataException("Missing cache drive.");
            if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
                throw new InvalidDataException("Local drive letter required.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Local fixed NTFS cache required.");
            if(Path.TrimEndingDirectorySeparator(cacheDirectory).Equals(Path.TrimEndingDirectorySeparator(root),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Use a dedicated cache directory, not the drive root.");
            CheckDirectory(cacheDirectory);
            token.ThrowIfCancellationRequested();
            bool localIdentity=verifyOnly||shareRoot is not null;
            progress?.Report(new(localIdentity?"Verifying local Lenovo identity and catalog":"Refreshing target Lenovo catalog",0,0));
            var catalog=!localIdentity?
                await FirmwareUpdates.CheckAsync(machineType,windowsVersion,"Unknown",token).ConfigureAwait(false):
                await FirmwareUpdates.CheckLocalAsync(token).ConfigureAwait(false);
            if(catalog.MachineType!=machineType||catalog.WindowsVersion!=windowsVersion)
                throw new InvalidDataException("Unexpected target catalog.");
            if(localIdentity&&(string.IsNullOrWhiteSpace(catalog.InstalledBios)||
                catalog.InstalledBios.Equals("Unknown",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Installed BIOS revision unavailable.");
            var entry=FirmwareCachePolicy.Create(catalog,packageId,sha256,certificateSha256);
            if(preview is not null&&!FirmwareCachePolicy.SamePackage(preview,entry.Candidate))
                throw new InvalidDataException("The catalog package changed since the preview. Check catalogs again.");
            string name=FirmwareDownloadPolicy.PackageName(entry.Candidate);
            string folder=Path.Combine(cacheDirectory,entry.Sha256);
            string lockPath=Path.Combine(cacheDirectory,entry.Sha256+".lock");

            // Persistent lock file. Do not unlink while other processes may open it.
            if(verifyOnly&&!Directory.Exists(folder)&&!File.Exists(folder))
                return new("Missing","Local cache entry not found; inspection does not download packages.",
                    Entry:entry,InstalledBios:catalog.InstalledBios,
                    Comparison:FirmwareCatalog.Compare(catalog.InstalledBios,entry.Candidate.Version));
            if(verifyOnly||File.Exists(lockPath))CheckFile(lockPath);
            using var cacheLock=verifyOnly?
                new FileStream(lockPath,FileMode.Open,FileAccess.Read,FileShare.None):
                new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            CheckFile(lockPath);
            token.ThrowIfCancellationRequested();
            if(Directory.Exists(folder)||File.Exists(folder))
            {
                CheckDirectory(folder);
                string savedExe=Path.Combine(folder,name);
                string savedManifest=Path.Combine(folder,"Review.json");
                CheckFile(savedManifest);
                FirmwareCacheEntry? stored;
                using(var input=new FileStream(savedManifest,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(input.Length is <=0 or >ManifestLimit)throw new InvalidDataException("Invalid cache metadata size.");
                    stored=JsonSerializer.Deserialize<FirmwareCacheEntry>(input,Codec.Json);
                }
                if(!FirmwareCachePolicy.Matches(stored,entry))
                    throw new InvalidDataException("Cached package identity or pins differ from the fresh catalog. Existing entry preserved.");
                CheckFile(savedExe);
                progress?.Report(new("Rechecking cached SHA-256 and Authenticode",0,0));
                var signature=FirmwareSignature.Inspect(savedExe,entry.Sha256);
                token.ThrowIfCancellationRequested();
                if(!Verified(entry,signature))
                    return new("Rejected","Cached package failed current hash, trust or pinned signer verification. Existing entry preserved.",null,entry,signature);
                return new(verifyOnly?"VerifiedForReview":"ReusedForReview",
                    "Fresh catalog, package hash, Windows trust and pinned signer verified. No installer launched.",
                    savedExe,entry,signature,localIdentity?catalog.InstalledBios:null,
                    localIdentity?FirmwareCatalog.Compare(catalog.InstalledBios,entry.Candidate.Version):null);
            }
            if(verifyOnly)
                return new("Missing","Local cache entry no longer exists; inspection does not download packages.",
                    Entry:entry,InstalledBios:catalog.InstalledBios,
                    Comparison:FirmwareCatalog.Compare(catalog.InstalledBios,entry.Candidate.Version));
            stage=Path.Combine(cacheDirectory,".staging-"+Guid.NewGuid().ToString("N"));
            if(Directory.Exists(stage)||File.Exists(stage))throw new IOException("Staging collision.");
            Directory.CreateDirectory(stage);createdStage=true;
            CheckDirectory(stage);
            partial=Path.Combine(stage,"package.download");
            stagedExe=Path.Combine(stage,name);
            manifest=Path.Combine(stage,"Review.json");
            var source=FirmwareDownloadPolicy.Source(entry.Candidate,entry.Sha256);
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous))
            {
                void Reserve(long length)
                {
                    if(drive.AvailableFreeSpace<length+64L*1024*1024)throw new IOException("Insufficient cache space.");
                }
                if(shareRoot is null)
                {
                    using var client=MediaDownload.CreateClient();
                    await MediaDownload.CopyAsync(client,source,output,Reserve,progress,token).ConfigureAwait(false);
                }
                else
                {
                    string shared=FirmwareSharePolicy.PackagePath(shareRoot,entry);
                    CheckShareDirectory(shareRoot);
                    CheckShareDirectory(Path.GetDirectoryName(shared)!);
                    CheckFile(shared);
                    using var input=new FileStream(shared,FileMode.Open,FileAccess.Read,FileShare.Read,
                        1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
                    long length=input.Length;
                    if(length<=0||length>FirmwareDownloadPolicy.MaxPackageBytes)
                        throw new InvalidDataException("Shared package outside the size limit.");
                    Reserve(length);
                    await FirmwareSharePolicy.CopyAsync(input,output,length,entry.Sha256,progress,token).ConfigureAwait(false);
                }
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial,stagedExe,false);
            using(var zone=new FileStream(stagedExe+":Zone.Identifier",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(zone))
                writer.Write("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl="+source.Uri.AbsoluteUri+"\r\n");
            progress?.Report(new("Checking Authenticode (not cancellable)",0,0));
            var inspected=FirmwareSignature.Inspect(stagedExe,entry.Sha256);
            token.ThrowIfCancellationRequested();
            if(!Verified(entry,inspected))
                result=new("Rejected","Downloaded package failed current hash, trust or pinned signer verification.",null,entry,inspected);
            else
            {
                using(var output=new FileStream(manifest,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(output,entry,Codec.Json);
                    if(output.Length>ManifestLimit)throw new InvalidDataException("Cache metadata too large.");
                    output.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                Directory.Move(stage,folder);createdStage=false;
                string savedExe=Path.Combine(folder,name);
                result=new(shareRoot is null?"CachedForReview":"StagedForReview","Package cached after fresh catalog, hash, trust and pinned signer verification. No installer launched.",
                    savedExe,entry,inspected with{File=savedExe});
            }
        }
        catch(OperationCanceledException)
        {
            result=new(token.IsCancellationRequested?"Cancelled":"Incomplete",token.IsCancellationRequested?"Cache operation cancelled.":"Catalog or download timed out.");
        }
        catch(Exception ex)
        {
            result=new("Incomplete",ex.GetType().Name+": "+ex.Message+". No firmware operation performed.");
        }
        if(createdStage&&stage is not null)
        {
            try
            {
                CheckDirectory(stage);
                foreach(string? path in new[]{partial,stagedExe,manifest})
                    if(path is not null&&File.Exists(path))
                    {CheckFile(path);File.Delete(path);}
                Directory.Delete(stage,false);
            }
            catch(Exception ex)
            {
                result=result with{Message=result.Message+" Staging cleanup incomplete ("+ex.GetType().Name+"); do not execute remaining files: "+stage};
            }
        }
        return result;
    }

    private static bool Verified(FirmwareCacheEntry entry,FirmwareSignatureReport report)=>
        FirmwareCachePolicy.SignatureMatches(entry,report.Status,report.Sha256,report.ExpectedHashMatches,report.CertificateSha256);

    private static void CheckDirectory(string path)
    {
        for(DirectoryInfo? dir=new(path);dir is not null;dir=dir.Parent)
            if(!dir.Exists||(dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("Missing, redirected or offline cache directory.");
    }

    private static void CheckShareDirectory(string path)
    {
        var dir=new DirectoryInfo(path);
        if(!dir.Exists||(dir.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Missing, redirected or offline shared directory.");
    }

    private static void CheckFile(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists||(file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Missing, redirected or offline cache file.");
    }
}
