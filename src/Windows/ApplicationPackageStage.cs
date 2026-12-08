using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class ApplicationPackageStage
{
    public static ApplicationPackageReport Stage(string zipPath,string version,string currentVersion,
        string digest,string existingParent,CancellationToken token=default)
    {
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Elevation required for protected staging.");
        if(!ApplicationUpdates.IsNewer(version,currentVersion))throw new InvalidDataException("Only a newer application version may be staged.");
        existingParent=FirmwareReportingPlanner.ClientPath(existingParent);
        var drive=new DriveInfo(Path.GetPathRoot(existingParent)!);
        if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Protected fixed NTFS destination required.");
        BootPathTrust.RequireTrusted(existingParent);
        string final=Path.Combine(existingParent,"LenovoBIOSManager-"+version+"-win-x64");
        if(final.Length>240||Directory.Exists(final)||File.Exists(final))
            throw new IOException("New version directory required; existing versions are never replaced.");
        using var zip=new FileStream(zipPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        // Validate the archive before creating a directory.
        _=ApplicationPackage.Inspect(zip,version,digest,token:token);
        string stage=Path.Combine(existingParent,".incomplete-"+Guid.NewGuid().ToString("N"));
        var root=new DirectoryInfo(stage);var acl=FirmwareReportingInfrastructure.BaseAcl();
        FirmwareReportingInfrastructure.CreateNewDirectory(root,acl);
        FirmwareReportingInfrastructure.VerifyAcl(root,acl);
        try
        {
            var result=ApplicationPackage.Inspect(zip,version,digest,stage,token);
            foreach(var f in result.Files)
            {
                var path=Path.Combine(stage,f.Name.Replace('/',Path.DirectorySeparatorChar));
                BootPathTrust.RequireTrusted(Path.GetDirectoryName(path)!,Path.GetFileName(path));
            }
            token.ThrowIfCancellationRequested();
            BootPathTrust.RequireTrusted(existingParent);
            Directory.Move(stage,final);
            return result with{Directory=final};
        }
        catch(Exception ex)
        {
            // Preserve incomplete resources; never delete or overwrite a
            // previous version, and never execute a file from this directory.
            throw new IOException("Staging incomplete; do not run files in "+stage+". "+ex.Message,ex);
        }
    }
}
