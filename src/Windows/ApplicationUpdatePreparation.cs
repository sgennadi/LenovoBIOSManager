using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record ApplicationPreparedVersion(string ZipPath,string Parent,ApplicationPackageReport Installed);

// Never overwrite the running version, the original archive, or an existing
// version directory. All paths used for launch are reverified separately.
public static class ApplicationUpdatePreparation
{
    public static async Task<ApplicationPreparedVersion> PrepareAsync(ApplicationRelease release,string current,string channel,
        string approvedHash,string parent,IProgress<TransferProgress>? progress=null,CancellationToken token=default)
    {
        _=ApplicationAssetDownload.Source(release,current,approvedHash);
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Elevation required for protected application staging.");
        parent=FirmwareReportingPlanner.ClientPath(parent);
        var drive=new DriveInfo(Path.GetPathRoot(parent)!);
        if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Existing protected local NTFS parent required.");
        BootPathTrust.RequireTrusted(parent);
        progress?.Report(new("Refreshing release metadata",0,0));
        var fresh=await ApplicationUpdates.CheckAsync(current,channel,token).ConfigureAwait(false);
        if(fresh.Status!="UpdateAvailable"||fresh.Release!=release)
            throw new InvalidDataException("Release metadata changed or is unavailable. Check for updates again.");
        token.ThrowIfCancellationRequested();
        // Reserve space for the pinned archive and the bounded expanded tree.
        if(drive.AvailableFreeSpace<release.AssetBytes!.Value+ApplicationPackage.MaxExpanded+64L*1024*1024)
            throw new IOException("Insufficient free space for verified side-by-side staging.");
        string suffix=Guid.NewGuid().ToString("N");
        string pending=Path.Combine(parent,".incomplete-update-"+suffix);
        string archiveDir=Path.Combine(parent,"UpdateArchive-"+release.Version+"-"+suffix);
        if(Path.Combine(archiveDir,release.AssetName!).Length>240)
            throw new IOException("Choose a shorter protected destination path.");
        var directory=new DirectoryInfo(pending);var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(directory,acl);
        FirmwareReportingInfrastructure.VerifyAcl(directory,acl);
        string zip=Path.Combine(pending,release.AssetName!);
        try
        {
            using(var client=MediaDownload.CreateClient())
            using(var output=new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous))
            {
                await ApplicationAssetDownload.CopyAsync(client,release,current,approvedHash,output,null,progress,token).ConfigureAwait(false);
                output.Flush(true);
            }
            BootPathTrust.RequireTrusted(pending,release.AssetName!);
            progress?.Report(new("Checking pinned ZIP and fixed package layout",0,0));
            using(var input=new FileStream(zip,FileMode.Open,FileAccess.Read,FileShare.Read))
                _=ApplicationPackage.Inspect(input,release.Version,approvedHash,token:token);
            token.ThrowIfCancellationRequested();
            BootPathTrust.RequireTrusted(parent);
            Directory.Move(pending,archiveDir);
            zip=Path.Combine(archiveDir,release.AssetName!);
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            // Do not echo a signed redirect URL or arbitrary HTTP diagnostics.
            throw new IOException("Download/verification incomplete ("+ex.GetType().Name+"). Do not execute files from "+pending+".");
        }
        token.ThrowIfCancellationRequested();
        progress?.Report(new("Staging and verifying the new version",0,0));
        string final=Path.Combine(parent,"LenovoBIOSManager-"+release.Version+"-win-x64");
        if(!Directory.Exists(final))
            _=ApplicationPackageStage.Stage(zip,release.Version,current,approvedHash,parent,token);
        // An existing version is accepted only if its entire tree matches
        // the independently pinned archive; never replace it in place.
        var verified=ApplicationPackageStage.VerifyInstalled(zip,release.Version,approvedHash,parent,token);
        return new(zip,parent,verified);
    }
}
