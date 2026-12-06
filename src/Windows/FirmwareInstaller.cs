using System.Diagnostics;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareReviewManifest(int Schema,string PackageName,FirmwareCatalogReport Catalog,
    FirmwareCandidate Selected,FirmwareSignatureReport Signature);
public sealed record FirmwareInstallReport(string Status,string Message,string? PackagePath=null,
    FirmwareCandidate? Candidate=null,FirmwareSignatureReport? Signature=null,FirmwareReadinessReport? Preflight=null,
    int? ProcessId=null,string? Journal=null);

public static class FirmwareInstaller
{
    private const string ManifestName="Review.json",IntentName="InstallerIntent.json";
    public static FirmwareInstallReport Inspect(string folder,string fileHash,string signerHash)
        =>Execute(folder,fileHash,signerHash,null,false);
    public static FirmwareInstallReport Launch(string folder,string fileHash,string signerHash,FirmwareInstallReport approved)
        =>Execute(folder,fileHash,signerHash,approved,true);

    private static FirmwareInstallReport Execute(string folder,string fileHash,string signerHash,
        FirmwareInstallReport? approved,bool launch)
    {
        bool attempted=false;
        string? journal=null,exe=null;
        try
        {
            if(!WmiProvider.IsAdministrator())return new("Blocked","Run as administrator on a test Lenovo.");
            if(!WimReadiness.IsSha256(fileHash)||!WimReadiness.IsSha256(signerHash))
                return new("Blocked","Independently trusted package and signer-certificate SHA-256 values required.");
            // Acquire both locks in fixed order. They coordinate this application,
            // not privileged external tools, and cannot cover the vendor's children.
            using var bios=new Mutex(false,@"Global\LenovoBiosManager_Preview_Write");
            using var boot=new Mutex(false,@"Global\LenovoBiosManager_BootNext_Write");
            bool biosOwned=false,bootOwned=false;
            try
            {
                try{biosOwned=bios.WaitOne(TimeSpan.Zero);}
                catch(AbandonedMutexException){biosOwned=true;return new("Blocked","Previous BIOS operation interrupted.");}
                if(!biosOwned)return new("Blocked","Another BIOS operation is running.");
                try{bootOwned=boot.WaitOne(TimeSpan.Zero);}
                catch(AbandonedMutexException){bootOwned=true;return new("Blocked","Previous boot operation interrupted.");}
                if(!bootOwned)return new("Blocked","Another boot operation is running.");
                folder=Path.GetFullPath(folder);
                string root=Path.GetPathRoot(folder)??"";
                if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
                    return new("Blocked","Local drive letter required.");
                var drive=new DriveInfo(root);
                if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                    return new("Blocked","Local fixed NTFS package directory required.");
                BootPathTrust.RequireTrusted(folder,ManifestName);
                using var manifestStream=File.OpenRead(Path.Combine(folder,ManifestName));
                if(manifestStream.Length is <=0 or >4194304)return new("Blocked","Invalid review manifest size.");
                var manifest=JsonSerializer.Deserialize<FirmwareReviewManifest>(manifestStream,Codec.Json)
                    ??throw new InvalidDataException("Missing review manifest.");
                if(manifest.Schema!=2||manifest.Selected is null||manifest.Catalog is null||manifest.Signature is null)
                    return new("Blocked","Download a fresh package using the original vendor filename (schema 2).");
                string name=FirmwareDownloadPolicy.PackageName(manifest.Selected);
                if(name!=manifest.PackageName||manifest.Signature.Status!="TrustedSignature"||
                    manifest.Signature.ExpectedHashMatches!=true||
                    !FirmwareInstallPolicy.PinsMatch(fileHash,signerHash,manifest.Signature.Sha256,manifest.Signature.CertificateSha256))
                    return new("Blocked","Manifest package identity or supplied pins do not match.");
                exe=Path.Combine(folder,name);
                journal=Path.Combine(folder,IntentName);
                BootPathTrust.RequireTrusted(folder,ManifestName,name);
                if(!CleanFolder(folder,name))
                    return new("Blocked","Package directory contains unexpected files or an earlier launch intent. Review manually; never retry automatically.");
                using var packageLock=File.OpenRead(exe);
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var current=FirmwareUpdates.CheckLocalAsync(deadline.Token).GetAwaiter().GetResult();
                var signature=FirmwareSignature.Inspect(exe,fileHash);
                if(signature.Status!="TrustedSignature"||signature.ExpectedHashMatches!=true||
                    !FirmwareInstallPolicy.PinsMatch(fileHash,signerHash,signature.Sha256,signature.CertificateSha256))
                    return new("Blocked","Fresh package signature or pins do not match.",exe,manifest.Selected,signature);
                var preflight=FirmwarePreflight.Inspect();
                var reason=FirmwareInstallPolicy.BlockReason(manifest.Catalog,manifest.Selected,current,preflight);
                if(reason is not null)return new("Blocked",reason,exe,manifest.Selected,signature,preflight);
                // Independent explicit user review of vendor prerequisites is still necessary.
                if(!launch)return new("ReviewBeforeLaunch",
                    "Preliminary checks passed. Verify the actual Lenovo publisher, exact model, update ordering and all vendor instructions before authorizing the vendor EXE. This is not proof of safe flash.",
                    exe,manifest.Selected,signature,preflight);
                if(approved is null||approved.Status!="ReviewBeforeLaunch"||approved.PackagePath!=exe||
                    approved.Candidate!=manifest.Selected||approved.Signature is null||
                    !FirmwareInstallPolicy.PinsMatch(fileHash,signerHash,approved.Signature.Sha256,approved.Signature.CertificateSha256))
                    return new("Blocked","The package differs from the reviewed preview.");
                var inventory=new WmiProvider().Scan();
                if(!inventory.IsLenovo||inventory.Warnings.Length!=0||
                    FirmwareCatalog.MachineType(inventory.Model)!=current.MachineType||inventory.BiosVersion!=current.InstalledBios)
                    return new("Blocked","Local BIOS identity changed before launch.");
                BootPathTrust.RequireTrusted(folder,ManifestName,name);
                if(!CleanFolder(folder,name))return new("Blocked","Package directory changed before launch.");
                // Record intent before invoking the installer. Do not delete or
                // overwrite this journal, even if the outcome is uncertain.
                using(var stream=new FileStream(journal,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(stream,new{Schema=1,CreatedUtc=DateTimeOffset.UtcNow,Package=name,
                        Catalog=current,Candidate=manifest.Selected,Signature=signature,Preflight=preflight,
                        Note="Operator authorized vendor installer launch. This record does not prove process creation or update success."},Codec.Json);
                    stream.Flush(true);
                }
                attempted=true;
                // Retain the original signed package and Mark of the Web. Do not
                // supply quiet/force/reboot switches or bypass Windows policy.
                using var process=Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,
                    Verb="open",WorkingDirectory=folder});
                if(process is null)return new("UnknownLaunchState","No process handle returned. Do not retry. Inspect the Lenovo installer and firmware.",exe,manifest.Selected,signature,preflight,Journal:journal);
                return new("InstallerStarted","Vendor installer launched. It may flash or restart using its own behavior. Follow Lenovo instructions. Do not run other BIOS tools until completion and a verified reboot.",
                    exe,manifest.Selected,signature,preflight,process.Id,journal);
            }
            finally
            {
                if(bootOwned)boot.ReleaseMutex();
                if(biosOwned)bios.ReleaseMutex();
            }
        }
        catch(Exception ex)
        {
            return new(attempted?"UnknownLaunchState":"Blocked",
                $"{ex.GetType().Name}: {ex.Message}. {(attempted?"Inspect vendor installer; no automatic retry.":"No installer launch attempted.")}",
                exe,Journal:journal);
        }
    }
    private static bool CleanFolder(string folder,string package)
    {
        var entries=Directory.EnumerateFileSystemEntries(folder).Select(p=>Path.GetFileName(p)).ToArray();
        return entries.Length==2&&entries.Contains(package,StringComparer.OrdinalIgnoreCase)&&
            entries.Contains(ManifestName,StringComparer.OrdinalIgnoreCase);
    }
}
