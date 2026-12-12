using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public static class FirmwareReportDelivery
{
    public const int MaxPending=256;
    public static string DeviceFolder(string share,string target)
    {
        if(!DirectoryInventoryPolicy.ValidFqdn(target)||!FirmwareSilentPolicy.ValidRelativePath(target))
            throw new ArgumentException("Valid supported computer FQDN required.");
        return FirmwareSharePolicy.ShareRoot(share)+"\\"+target.ToLowerInvariant();
    }

    public static string FileName(string digest,bool pending=false)
    {
        if(!WimReadiness.IsSha256(digest))throw new ArgumentException("Valid report digest required.");
        return (pending?"Pending-":"Report-")+digest.ToUpperInvariant()+".json";
    }

    public static byte[] Encode(FirmwareWaveResultReport report,DateTimeOffset now)
    {
        if(FirmwareDashboard.InvalidReason(report,now) is string reason)throw new InvalidDataException(reason);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(report,Codec.Json);
        if(bytes.Length is <=0 or >FirmwareDashboard.MaxBytes)throw new InvalidDataException("Report exceeds size limit.");
        return bytes;
    }

    public static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));

    public static bool MatchesJob(FirmwareWaveResultReport r,FirmwareWaveJob job,string jobHash)
    {
        var target=job.Queue.Targets.SingleOrDefault(t=>t.Wave==job.Wave&&
            string.Equals(t.Target,r.Target,StringComparison.OrdinalIgnoreCase));
        if(target is null||!string.Equals(r.JobSha256,jobHash,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(r.PackageSha256,job.Queue.Package.Sha256,StringComparison.OrdinalIgnoreCase)||
            r.Wave is int wave&&wave!=job.Wave||r.CapturedUtc<job.CreatedUtc)return false;
        return r.Verification is not {MachineType:not null} v||
            v.MachineType==job.Queue.MachineType&&v.PreviousBios==target.Before.BiosVersion&&
            FirmwareVerification.SameVersion(v.TargetBios,job.Queue.Package.Candidate.Version);
    }

    public static byte[] ReadBytes(string path)
    {
        var attr=File.GetAttributes(path);
        if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Redirected or unavailable report.");
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >FirmwareDashboard.MaxBytes)
            throw new InvalidDataException("Report size outside limit.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
        if(input.ReadByte()!=-1)throw new InvalidDataException("Report grew while reading.");
        return bytes;
    }

    public static FirmwareWaveResultReport Decode(byte[] bytes,DateTimeOffset now)
    {
        if(bytes.Length is <=0 or >FirmwareDashboard.MaxBytes)throw new InvalidDataException("Report size outside limit.");
        var r=JsonSerializer.Deserialize<FirmwareWaveResultReport>(bytes,Codec.Json);
        if(FirmwareDashboard.InvalidReason(r,now) is string reason)throw new InvalidDataException(reason);
        return r!;
    }

    // The caller must hold the protected spool lock and establish source,
    // destination and device trust through both callbacks. Returning false
    // retains a report belonging to another reviewed job/manifest.
    public static bool DeliverPending(string path,string destination,string target,FirmwareWaveJob job,
        string jobHash,string manifestHash,DateTimeOffset now,Action verifySource,Action verifyDestination)
    {
        verifySource();
        byte[] bytes=ReadBytes(path);
        if(Path.GetFileName(path)!=FileName(Digest(bytes),true))
            throw new InvalidDataException("Pending filename digest mismatch; preserved.");
        var queued=Decode(bytes,now);
        if(!string.Equals(queued.JobSha256,jobHash,StringComparison.OrdinalIgnoreCase)||
            !string.Equals(queued.ManifestSha256,manifestHash,StringComparison.OrdinalIgnoreCase))
            return false;
        if(!string.Equals(queued.Target,target,StringComparison.OrdinalIgnoreCase)||
            !MatchesJob(queued,job,jobHash))
            throw new InvalidDataException("Pending report differs from reviewed job or local device; preserved.");
        verifyDestination();
        PublishBytes(destination,bytes);
        // Do not remove a pending source until the destination has been read
        // back by PublishBytes and the protected source is revalidated.
        verifySource();
        if(!ReadBytes(path).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Pending bytes changed; preserved.");
        File.Delete(path);
        return true;
    }

    // Caller supplies an existing, access-controlled directory. No overwrite.
    // Exact existing bytes are an idempotent delivery acknowledgement, not attestation.
    public static string PublishBytes(string directory,byte[] bytes,bool pending=false)=>
        PublishNamedBytes(directory,bytes,FileName(Digest(bytes),pending),FirmwareDashboard.MaxBytes);

    internal static string PublishNamedBytes(string directory,byte[] bytes,string name,int maxBytes)
    {
        if(bytes.Length<=0||bytes.Length>maxBytes||maxBytes>FirmwareDashboard.MaxBytes||
            Path.GetFileName(name)!=name)throw new InvalidDataException("Invalid report size or filename.");
        string destination=Path.Combine(directory,name);
        bool ExistingMatches()
        {
            byte[] existing;
            try{existing=ReadBytes(destination);}
            catch(FileNotFoundException){return false;}
            if(!existing.AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Existing report has conflicting bytes; preserved.");
            return true;
        }
        if(ExistingMatches())return destination;
        string temp=Path.Combine(directory,".pending-"+Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {owned=true;output.Write(bytes);output.Flush(true);}
            try{File.Move(temp,destination,false);owned=false;}
            catch(IOException)
            {
                if(!ExistingMatches())throw;
            }
            if(!ExistingMatches())throw new IOException("Published report could not be read back.");
            return destination;
        }
        finally
        {
            if(owned)
                try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
