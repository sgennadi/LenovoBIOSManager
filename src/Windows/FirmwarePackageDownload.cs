using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record FirmwareDownloadResult(string Status,string Message,string? Directory=null,
    string? PackagePath=null,FirmwareCandidate? Candidate=null,FirmwareSignatureReport? Signature=null);

public static class FirmwarePackageDownload
{
    public static async Task<FirmwareDownloadResult> DownloadAsync(string packageId,string expectedHash,string parent,
        FirmwareCatalogReport? approved=null,IProgress<TransferProgress>? progress=null,CancellationToken token=default)
    {
        string? folder=null,partial=null,exe=null;
        bool createdFolder=false,createdPartial=false,createdExe=false,keep=false;
        FirmwareDownloadResult result;
        try
        {
            if(!WimReadiness.IsSha256(expectedHash))
                throw new ArgumentException("Independently trusted SHA-256 is required.");
            parent=Path.GetFullPath(parent);
            string root=Path.GetPathRoot(parent)??throw new InvalidDataException("Missing destination drive.");
            if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
                throw new InvalidDataException("Local drive letter required.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Local fixed NTFS directory required.");
            for(DirectoryInfo? dir=new(parent);dir is not null;dir=dir.Parent)
                if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Missing or redirected destination directory.");
            token.ThrowIfCancellationRequested();
            progress?.Report(new("Refreshing local Lenovo catalog",0,0));
            var current=await FirmwareUpdates.CheckLocalAsync(token);
            var candidate=FirmwareDownloadPolicy.Select(current,packageId);
            if(approved is not null&&
                (approved.MachineType!=current.MachineType||approved.WindowsVersion!=current.WindowsVersion||
                approved.InstalledBios!=current.InstalledBios||
                !FirmwareDownloadPolicy.SameCandidate(FirmwareDownloadPolicy.Select(approved,packageId),candidate)))
                throw new InvalidDataException("Catalog or local BIOS changed since preview. Check again.");
            var source=FirmwareDownloadPolicy.Source(candidate,expectedHash);
            token.ThrowIfCancellationRequested();
            folder=Path.Combine(parent,"LenovoBIOS-"+Guid.NewGuid().ToString("N"));
            if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("Destination collision.");
            Directory.CreateDirectory(folder);createdFolder=true;
            partial=Path.Combine(folder,"bios-package.download");
            string packageName=FirmwareDownloadPolicy.PackageName(candidate);
            exe=Path.Combine(folder,packageName);
            using(var client=MediaDownload.CreateClient())
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous))
            {
                createdPartial=true;
                await MediaDownload.CopyAsync(client,source,output,length=>{
                    if(drive.AvailableFreeSpace<length+64L*1024*1024)
                        throw new IOException("Insufficient download space.");
                },progress,token);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial,exe,false);createdPartial=false;createdExe=true;
            // Preserve normal Windows internet-zone treatment even though the
            // application downloaded the bytes directly with HttpClient.
            using(var zone=new FileStream(exe+":Zone.Identifier",FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(zone))
                writer.Write("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl="+source.Uri.AbsoluteUri+"\r\n");
            progress?.Report(new("Checking Authenticode (not cancellable)",0,0));
            var signature=FirmwareSignature.Inspect(exe,expectedHash);
            token.ThrowIfCancellationRequested();
            if(signature.Status!="TrustedSignature"||signature.ExpectedHashMatches!=true)
                result=new("Rejected","Package failed pinned hash or Windows trust verification; it will not be retained as an installer.",folder,null,candidate,signature);
            else
            {
                using var manifest=new FileStream(Path.Combine(folder,"Review.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(manifest,new{Schema=2,PackageName=packageName,CreatedUtc=DateTimeOffset.UtcNow,Catalog=current,
                    Selected=candidate,Signature=signature,Note="Download for manual review only. Not an applicability or flash authorization."},Codec.Json);
                manifest.Flush(true);
                keep=true;
                result=new("DownloadedForReview","SHA-256 and Windows signature verified. Verify Lenovo publisher, exact applicability, dependencies and release notes before running. No installer launched.",folder,exe,candidate,signature);
            }
        }
        catch(OperationCanceledException){result=new(token.IsCancellationRequested?"Cancelled":"Incomplete",token.IsCancellationRequested?"Download cancelled.":"Download timed out.",folder);}
        catch(Exception ex){result=new("Incomplete",$"{ex.GetType().Name}: {ex.Message}. No firmware operation performed.",folder);}
        if(!keep&&createdFolder&&folder is not null)
        {
            try
            {
                if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Destination changed to a reparse point.");
                if(createdPartial&&partial is not null)File.Delete(partial);
                if(createdExe&&exe is not null)File.Delete(exe);
                Directory.Delete(folder,false);
                result=result with{Directory=null};
            }
            catch(Exception ex)
            {
                result=result with{Message=result.Message+$" Cleanup incomplete ({ex.GetType().Name}); do not execute any remaining files: {folder}"};
            }
        }
        return result;
    }
}
