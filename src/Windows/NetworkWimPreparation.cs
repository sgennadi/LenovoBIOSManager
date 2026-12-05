using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class NetworkWimPreparation
{
    public static async Task<WimPreparationResult> PrepareAsync(string wimUrl,string wimHash,
        string sdiUrl,string sdiHash,string parent,bool allowHttp,bool backupBcd,
        IProgress<TransferProgress>? progress,CancellationToken token)
    {
        if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator required.",null);
        string? temp=null;
        bool ownsWim=false,ownsSdi=false,ownsFolder=false;
        WimPreparationResult result;
        try
        {
            var ws=MediaDownload.Source(wimUrl,wimHash,"WIM",MediaDownload.MaxWim,allowHttp);
            var ss=MediaDownload.Source(sdiUrl,sdiHash,"SDI",MediaDownload.MaxSdi,allowHttp);
            if(ws.Uri.Equals(ss.Uri))throw new ArgumentException("WIM and SDI URLs must differ.");
            parent=Path.GetFullPath(parent);
            string root=Path.GetPathRoot(parent)??throw new InvalidDataException("Missing destination volume.");
            if(root.Length!=3||root[1]!=':'||root[2]!='\\'||!char.IsAsciiLetter(root[0]))
                throw new InvalidDataException("Local drive required.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Local fixed NTFS staging required.");
            for(DirectoryInfo? dir=new(parent);dir is not null;dir=dir.Parent)
                if(!dir.Exists||(dir.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Missing or redirected staging parent.");
            token.ThrowIfCancellationRequested();
            temp=Path.Combine(parent,"Download-"+Guid.NewGuid().ToString("N"));
            if(Directory.Exists(temp)||File.Exists(temp))throw new IOException("Download folder collision.");
            Directory.CreateDirectory(temp);ownsFolder=true;
            string wim=Path.Combine(temp,"boot.wim"),sdi=Path.Combine(temp,"boot.sdi");
            void CheckSpace(long bytes)
            {if(drive.AvailableFreeSpace<bytes+256L*1024*1024)throw new IOException("Insufficient staging space.");}
            using var client=MediaDownload.CreateClient();
            long wimBytes;
            using(var target=new FileStream(wim,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous))
            {
                ownsWim=true;
                var verified=await MediaDownload.CopyAsync(client,ws,target,n=>CheckSpace(2*n),progress,token);
                target.Flush(true);wimBytes=verified.Bytes;
            }
            using(var target=new FileStream(sdi,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous))
            {
                ownsSdi=true;
                await MediaDownload.CopyAsync(client,ss,target,n=>CheckSpace(wimBytes+2*n),progress,token);
                target.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            using var wimLock=File.OpenRead(wim);
            using var sdiLock=File.OpenRead(sdi);
            progress?.Report(new("Offline preparation (not cancellable)",0,0));
            result=await WimPreparation.PrepareAsync(wim,sdi,parent,backupBcd,ws.Sha256,ss.Sha256);
        }
        catch(OperationCanceledException)
        {result=new(token.IsCancellationRequested?"Cancelled":"Incomplete",token.IsCancellationRequested?"Download cancelled.":"Download timed out.",null);}
        catch(Exception ex)
        {result=new("Incomplete",$"{ex.GetType().Name}: {ex.Message}. No boot scheduled.",null);}
        if(temp is not null&&ownsFolder)
        {
            try
            {
                if((File.GetAttributes(temp)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Download directory became a reparse point.");
                if(ownsWim)File.Delete(Path.Combine(temp,"boot.wim"));
                if(ownsSdi)File.Delete(Path.Combine(temp,"boot.sdi"));
                Directory.Delete(temp,false);
            }
            catch(Exception ex)
            {result=result with{Message=result.Message+$" Cache cleanup incomplete ({ex.GetType().Name}): {temp}"};}
        }
        return result;
    }
}
