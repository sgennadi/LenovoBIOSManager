using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record WimPreparationResult(string Status,string Message,string? Directory,
    string? OfflineStore=null,string? WimSha256=null,string? SdiSha256=null,string? BcdBackup=null);

public static class WimPreparation
{
    public static (string Wim,string Sdi) MediaFiles(string mediaRoot)
    {
        string root=Path.GetFullPath(mediaRoot);
        string wim=Path.Combine(root,"sources","boot.wim"),sdi=Path.Combine(root,"boot","boot.sdi");
        if(!File.Exists(wim)||!File.Exists(sdi))
            throw new FileNotFoundException("Select the root of a mounted Windows PE/Setup ISO or extracted media.");
        return(wim,sdi);
    }
    public static async Task<WimPreparationResult> PrepareAsync(string wim,string sdi,string parent,bool backupBcd,string? expectedWimHash=null,string? expectedSdiHash=null)
    {
        string? folder=null;
        try
        {
            if(!WmiProvider.IsAdministrator())return new("Blocked","Administrator rights required for offline BCDEdit.",null);
            if(!Environment.Is64BitProcess||System.Runtime.InteropServices.RuntimeInformation.OSArchitecture!=System.Runtime.InteropServices.Architecture.X64)
                return new("Blocked","Preview supports Windows AMD64 only.",null);
            wim=Path.GetFullPath(wim);sdi=Path.GetFullPath(sdi);parent=Path.GetFullPath(parent);
            var root=Path.GetPathRoot(parent)??throw new InvalidDataException("Destination volume unavailable.");
            var drive=new DriveInfo(root);
            if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Select an existing local fixed NTFS destination folder.",null);
            for(DirectoryInfo? p=new DirectoryInfo(parent);p is not null;p=p.Parent)
                if(!p.Exists||(p.Attributes&FileAttributes.ReparsePoint)!=0)
                    return new("Blocked","Destination must exist and contain no reparse-point ancestors.",null);
            var before=WimReader.Inspect(wim);
            if(!before.Eligible)return new("Blocked",string.Join(" ",before.Warnings.DefaultIfEmpty("WIM metadata not eligible.")),null);
            if(!Path.GetExtension(sdi).Equals(".sdi",StringComparison.OrdinalIgnoreCase))
                return new("Blocked","Select a boot.sdi file.",null);
            long sdiSize=new FileInfo(sdi).Length;
            if(sdiSize<4096||sdiSize>128*1024*1024)
                return new("Blocked","SDI size outside preview limit.",null);
            if(drive.AvailableFreeSpace<before.FileSize+sdiSize+128L*1024*1024)
                return new("Blocked","Insufficient staging space.",null);
            folder=Path.Combine(parent,$"WinPE-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            string stagedWim=Path.Combine(folder,"boot.wim"),stagedSdi=Path.Combine(folder,"boot.sdi");
            string store=Path.Combine(folder,"Offline.bcd");
            Guid loader=Guid.NewGuid(),ram=Guid.NewGuid();
            // Construct and validate every offline command before copying any files.
            _=WimBcdPlan.Build(store,stagedWim,stagedSdi,loader,ram);
            Directory.CreateDirectory(folder);
            string wimHash=await CopyAndVerifyAsync(wim,stagedWim,8L*1024*1024*1024);
            string sdiHash=await CopyAndVerifyAsync(sdi,stagedSdi,128L*1024*1024);
            if((expectedWimHash is not null&&!wimHash.Equals(expectedWimHash,StringComparison.OrdinalIgnoreCase))||
                (expectedSdiHash is not null&&!sdiHash.Equals(expectedSdiHash,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Final staged files do not match pinned download hashes.");
            using(var stream=File.OpenRead(stagedSdi))
            {
                byte[] header=new byte[8];stream.ReadExactly(header);
                if(!WimMetadata.IsSdiHeader(header))throw new InvalidDataException("SDI header not recognized.");
            }
            var after=WimReader.Inspect(stagedWim);
            if(!after.Eligible||after.BootIndex!=before.BootIndex||after.ImageCount!=before.ImageCount||after.FileSize!=before.FileSize)
                throw new InvalidDataException("Staged WIM does not match the inspected metadata.");
            string log=Path.Combine(folder,"BcdValidation.log");
            string? backup=null;
            if(backupBcd)
            {
                backup=Path.Combine(folder,"SystemBCD.backup");
                await RunBcdAsync(["/export",backup],log);
                if(!File.Exists(backup)||new FileInfo(backup).Length==0)
                    throw new IOException("System BCD export missing.");
            }
            await CreateOfflineStoreAsync(store,stagedWim,stagedSdi,loader,ram,log);
            var manifest=new {Schema=1,CreatedUtc=DateTimeOffset.UtcNow,State="OfflinePrepared",
                LoaderId=loader,RamdiskId=ram,Wim="boot.wim",Sdi="boot.sdi",OfflineStore="Offline.bcd",
                WimSha256=wimHash,SdiSha256=sdiHash,Metadata=after,
                Note="Offline BCD only. No live BCD or UEFI variables changed. Authenticity and bootability are not verified."};
            using(var stream=new FileStream(Path.Combine(folder,"manifest.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,manifest,Codec.Json);stream.Flush(true);
            }
            return new("OfflinePrepared","Files copied, hashes checked, metadata inspected and isolated BCD created. No boot scheduled.",folder,store,wimHash,sdiHash,backup);
        }
        catch(Exception ex)
        {
            // Keep partial outputs for diagnosis; never recursively delete a caller path.
            return new("Incomplete",$"{ex.GetType().Name}: {ex.Message}. Partial staging may remain; no live BCD mutation attempted.",folder);
        }
    }
    // Shared by the real preparation path and the Windows integration harness.
    // It accepts a new offline store only, never the active BCD.
    internal static async Task CreateOfflineStoreAsync(string store,string wim,string sdi,
        Guid loader,Guid ram,string log)
    {
        if(!WmiProvider.IsAdministrator())throw new UnauthorizedAccessException("Administrator required.");
        if(File.Exists(store)||Directory.Exists(store))throw new IOException("Offline store must not already exist.");
        if(!File.Exists(wim)||!File.Exists(sdi))throw new FileNotFoundException("Staged files missing.");
        if(string.Equals(store,wim,StringComparison.OrdinalIgnoreCase)||
            string.Equals(store,sdi,StringComparison.OrdinalIgnoreCase)||
            string.Equals(store,log,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Separate offline store, input and log paths required.");
        var commands=WimBcdPlan.Build(store,wim,sdi,loader,ram);
        foreach(var args in commands)await RunBcdAsync(args,log);
        if(!File.Exists(store)||new FileInfo(store).Length==0)
            throw new IOException("Offline BCD store missing.");
        // A second read explicitly targets the new store and verifies object presence
        // by full GUID rather than localized field labels.
        string readback=await RunBcdAsync(["/store",store,"/enum","all","/v"],log);
        foreach(Guid id in new[]{loader,ram,new Guid("9dea862c-5cdd-4e70-acc1-f32b344d4795")})
            if(!readback.Contains(id.ToString("B"),StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Offline BCD readback missing object {id:B}.");
        if(!readback.Contains("winload.efi",StringComparison.OrdinalIgnoreCase)||
            !readback.Contains(Path.GetFileName(wim),StringComparison.OrdinalIgnoreCase)||
            !readback.Contains(Path.GetFileName(sdi),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Offline BCD readback missing expected loader or image paths.");
    }
    private static async Task<string> CopyAndVerifyAsync(string source,string destination,long limit)
    {
        using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan|FileOptions.Asynchronous);
        long expected=input.Length;
        if(expected<=0||expected>limit)throw new InvalidDataException("Source size outside preview limit.");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long copied=0;
        byte[] buffer=new byte[1024*1024];
        using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan))
        {
            int count;
            while((count=await input.ReadAsync(buffer))!=0)
            {
                copied+=count;
                if(copied>expected||copied>limit)throw new InvalidDataException("Source changed during copy.");
                hash.AppendData(buffer,0,count);
                await output.WriteAsync(buffer.AsMemory(0,count));
            }
            if(copied!=expected||input.Length!=expected)throw new InvalidDataException("Source changed during copy.");
            output.Flush(true);
        }
        string sourceHash=Convert.ToHexString(hash.GetHashAndReset());
        using var verify=new FileStream(destination,FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        string actual=Convert.ToHexString(await SHA256.HashDataAsync(verify));
        if(verify.Length!=expected||actual!=sourceHash)throw new IOException("Staged file verification failed.");
        return actual;
    }
    private static async Task<string> RunBcdAsync(string[] args,string log)
    {
        // Defense in depth: only explicit offline-store operations or read-only system export.
        if(!(args.Length>=2&&args[0]=="/createstore"||
            args.Length>=3&&args[0]=="/store"||
            args.Length==2&&args[0]=="/export"))
            throw new InvalidOperationException("Unexpected BCDEdit operation.");
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"bcdedit.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var proc=Process.Start(start)??throw new IOException("Could not start BCDEdit.");
        Task<string> stdout=proc.StandardOutput.ReadToEndAsync(),stderr=proc.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try{await proc.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){try{proc.Kill(true);}catch{}throw new TimeoutException("Offline BCDEdit timed out.");}
        string output=await stdout,errors=await stderr;
        await File.AppendAllTextAsync(log,$"\n> {string.Join(" ",args.Select(a=>$"\"{a}\""))}\n{output}\n{errors}\nExit: {proc.ExitCode}\n");
        if(proc.ExitCode!=0)throw new IOException($"BCDEdit failed ({proc.ExitCode}); see BcdValidation.log.");
        return output;
    }
}
