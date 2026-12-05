using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public sealed record IsoInspectionResult(string Status,string Message,WimReport? Wim=null,long? SdiBytes=null,bool? SdiHeaderRecognized=null);

public static class IsoPreparation
{
    public static IsoInspectionResult Inspect(string iso)
    {
        try
        {
            using var media=IsoMount.Open(iso);
            media.VerifyMapping();
            var files=WimPreparation.MediaFiles(media.Root);
            var report=WimReader.Inspect(files.Wim);
            using var sdi=File.OpenRead(files.Sdi);
            long bytes=sdi.Length;
            bool headerOk=false;
            if(bytes>=8)
            {
                byte[] header=new byte[8];sdi.ReadExactly(header);
                headerOk=WimMetadata.IsSdiHeader(header);
            }
            media.VerifyMapping();
            bool eligible=report.Eligible&&headerOk&&bytes>=4096&&bytes<=128L*1024*1024;
            return new(eligible?"Eligible":"NotEligible",
                "Read-only ISO inspection. Source files not executed; bootability and authenticity are not verified.",
                report,bytes,headerOk);
        }
        catch(Exception ex){return new("Unavailable",$"{ex.GetType().Name}: {ex.Message}");}
    }
    public static async Task<WimPreparationResult> PrepareAsync(string iso,string parent,bool backupBcd)
    {
        try
        {
            using var media=IsoMount.Open(iso);
            media.VerifyMapping();
            var files=WimPreparation.MediaFiles(media.Root);
            var result=await WimPreparation.PrepareAsync(files.Wim,files.Sdi,parent,backupBcd);
            try{media.VerifyMapping();}
            catch(Exception ex)
            {
                return result with{Status="Incomplete",Message="ISO mapping changed during preparation: "+ex.Message};
            }
            return result;
        }
        catch(Exception ex){return new("Blocked",$"{ex.GetType().Name}: {ex.Message}",null);}
    }
}
