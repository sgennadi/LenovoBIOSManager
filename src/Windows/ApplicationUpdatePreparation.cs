using System.Security.Cryptography;
using System.Text;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record ApplicationPreparedVersion(string ZipPath,string Parent,ApplicationPackageReport Installed);

internal sealed record ApplicationPreparationActions(
    Func<string,string,CancellationToken,Task<ApplicationUpdateReport>> Refresh,
    Func<ApplicationRelease,string,string,Stream,IProgress<TransferProgress>?,CancellationToken,Task> Download)
{
    internal static ApplicationPreparationActions Native()=>new(ApplicationUpdates.CheckAsync,async(release,current,pin,output,progress,token)=>{
        using var client=MediaDownload.CreateClient();
        await ApplicationAssetDownload.CopyAsync(client,release,current,pin,output,null,progress,token).ConfigureAwait(false);
    });
}

// Never overwrite the running version, the original archive, or an existing
// version directory. Verified archives can be reused only after revalidation.
public static class ApplicationUpdatePreparation
{
    public static Task<ApplicationPreparedVersion> PrepareAsync(ApplicationRelease release,string current,string channel,
        string approvedHash,string parent,IProgress<TransferProgress>? progress=null,CancellationToken token=default)=>
        PrepareAsync(release,current,channel,approvedHash,parent,ApplicationPreparationActions.Native(),progress,token);

    internal static string ArchiveName(string version,string digest)
    {
        if(!ApplicationUpdates.ValidVersion(version)||!WimReadiness.IsSha256(digest))
            throw new InvalidDataException("Valid version and independent digest required.");
        return "UpdateArchive-"+Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(version+"|"+digest.ToUpperInvariant())));
    }

    // Missing only: do not treat permission errors, files or redirected
    // directories as a cache miss that might be overwritten.
    private static bool Exists(string path)
    {
        try{_=File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }

    private static string VerifyArchive(string directory,ApplicationRelease release,string approvedHash,CancellationToken token)
    {
        var info=new DirectoryInfo(directory);
        BootPathTrust.RequireTrusted(directory,release.AssetName!);
        var entries=info.EnumerateFileSystemInfos().Take(2).ToArray();
        if(entries.Length!=1||entries[0] is not FileInfo entry||entry.Name!=release.AssetName)
            throw new InvalidDataException("Unexpected cached archive contents; existing files preserved.");
        using var input=new FileStream(entry.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length!=release.AssetBytes)throw new InvalidDataException("Cached archive size differs from current release metadata.");
        _=ApplicationPackage.Inspect(input,release.Version,approvedHash,token:token);
        return entry.FullName;
    }

    internal static async Task<ApplicationPreparedVersion> PrepareAsync(ApplicationRelease release,string current,string channel,
        string approvedHash,string parent,ApplicationPreparationActions actions,IProgress<TransferProgress>? progress=null,
        CancellationToken token=default)
    {
        _=ApplicationAssetDownload.Source(release,current,approvedHash);
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Elevation required for protected application staging.");
        parent=FirmwareReportingPlanner.ClientPath(parent);
        var drive=new DriveInfo(Path.GetPathRoot(parent)!);
        if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Existing protected local NTFS parent required.");
        BootPathTrust.RequireTrusted(parent);
        progress?.Report(new("Refreshing release metadata",0,0));
        var fresh=await actions.Refresh(current,channel,token).ConfigureAwait(false);
        if(fresh.Status!="UpdateAvailable"||fresh.Release!=release)
            throw new InvalidDataException("Release metadata changed or is unavailable. Check for updates again.");
        token.ThrowIfCancellationRequested();
        string archiveDir=Path.Combine(parent,ArchiveName(release.Version,approvedHash));
        string final=Path.Combine(parent,"LenovoBIOSManager-"+release.Version+"-win-x64");
        if(Path.Combine(archiveDir,release.AssetName!).Length>240||final.Length>240)
            throw new IOException("Choose a shorter protected destination path.");
        bool hasArchive=Exists(archiveDir),hasVersion=Exists(final);
        // Reuse an already verified archive without reserving download space.
        // A prepared version needs no additional expanded-tree space.
        long required=(hasArchive?0:release.AssetBytes!.Value)+(hasVersion?0:ApplicationPackage.MaxExpanded);
        if(required>0&&drive.AvailableFreeSpace<required+64L*1024*1024)
            throw new IOException("Insufficient free space for verified side-by-side staging.");

        string zip;
        if(hasArchive)
        {
            progress?.Report(new("Rechecking existing pinned archive",0,0));
            zip=VerifyArchive(archiveDir,release,approvedHash,token);
        }
        else
        {
            string pending=Path.Combine(parent,".incomplete-update-"+Guid.NewGuid().ToString("N"));
            var directory=new DirectoryInfo(pending);var acl=FirmwareReportingInfrastructure.BaseAcl();
            FirmwareReportingInfrastructure.CreateNewDirectory(directory,acl);
            FirmwareReportingInfrastructure.VerifyAcl(directory,acl);
            try
            {
                using(var output=new FileStream(Path.Combine(pending,release.AssetName!),FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous))
                {
                    await actions.Download(release,current,approvedHash,output,progress,token).ConfigureAwait(false);
                    output.Flush(true);
                }
                progress?.Report(new("Checking pinned ZIP and fixed package layout",0,0));
                _=VerifyArchive(pending,release,approvedHash,token);
                token.ThrowIfCancellationRequested();
                BootPathTrust.RequireTrusted(parent);
                // Exclusive publication. A concurrent writer or existing
                // conflicting path is not overwritten, repaired or deleted.
                Directory.Move(pending,archiveDir);
                zip=Path.Combine(archiveDir,release.AssetName!);
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                // Do not echo a signed redirect URL or arbitrary HTTP diagnostics.
                throw new IOException("Download/verification incomplete ("+ex.GetType().Name+"). Do not execute files from "+pending+".");
            }
        }
        token.ThrowIfCancellationRequested();
        BootPathTrust.RequireTrusted(archiveDir,release.AssetName!);
        if(!Exists(final))
        {
            progress?.Report(new("Staging the verified version",0,0));
            _=ApplicationPackageStage.Stage(zip,release.Version,current,approvedHash,parent,token);
        }
        // Reuse requires exact full-tree and archive verification. No repair
        // in place, no fallback download for a conflicting cached archive.
        progress?.Report(new("Verifying the installed version",0,0));
        var verified=ApplicationPackageStage.VerifyInstalled(zip,release.Version,approvedHash,parent,token);
        return new(zip,parent,verified);
    }
}
