using System.Text.Json;

namespace LenovoBiosManager.Core;

public static class FleetProfileReportDelivery
{
    public static string FileName(byte[] bytes,bool pending=false)=>
        (pending?"ProfilePending-":"Profile-")+FirmwareReportDelivery.Digest(bytes)+".json";

    public static string Save(string folder,FleetProfileObservation report,FleetProfileManifest manifest,string hash,
        DateTimeOffset now,bool pending=false)
    {
        FleetProfileObservations.Validate(report,manifest,hash,now);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(report,Codec.Json);
        return FirmwareReportDelivery.PublishNamedBytes(folder,bytes,FileName(bytes,pending),FleetProfileObservations.MaxBytes);
    }

    // The caller holds the protected local spool lock, checks device identity,
    // and establishes trust in both directories. Unrelated manifests remain queued.
    public static bool DeliverPending(string path,string destination,string target,FleetProfileManifest manifest,
        string hash,DateTimeOffset now,Action verifySource,Action verifyDestination)
    {
        verifySource();
        byte[] bytes=FirmwareReportDelivery.ReadBytes(path);
        if(bytes.Length>FleetProfileObservations.MaxBytes||Path.GetFileName(path)!=FileName(bytes,true))
            throw new InvalidDataException("Invalid pending report size or digest.");
        var report=JsonSerializer.Deserialize<FleetProfileObservation>(bytes,Codec.Json)
            ??throw new InvalidDataException("Empty pending report.");
        if(!string.Equals(report.ManifestSha256,hash,StringComparison.OrdinalIgnoreCase))return false;
        FleetProfileObservations.Validate(report,manifest,hash,now);
        if(!string.Equals(report.Target,target,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Pending report belongs to another computer.");
        verifyDestination();
        FirmwareReportDelivery.PublishNamedBytes(destination,bytes,FileName(bytes),FleetProfileObservations.MaxBytes);
        verifySource();
        if(!FirmwareReportDelivery.ReadBytes(path).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Pending bytes changed; preserved.");
        File.Delete(path);
        return true;
    }
}
