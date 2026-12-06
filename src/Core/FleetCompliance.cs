using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record FleetSettingDifference(string Name,string Status,string? Expected,string? Actual);
public sealed record FleetComplianceRow(string Target,string Model,string Bios,string ScanStatus,string Status,
    string Detail,DateTimeOffset? CapturedAt,int Matched,int Changed,int Missing,int Extra,int Ambiguous,
    FleetSettingDifference[] Differences)
{
    public int DifferenceCount=>Changed+Missing+Extra+Ambiguous;
    public bool DifferencesTruncated=>DifferenceCount>Differences.Length;
}
public sealed record FleetComplianceGroup(string Model,string Bios,int Total,int Compliant,int NonCompliant,
    int Review,int NotApplicable);
public sealed record FleetComplianceReport(string Status,string Mode,string ReferenceName,string ReferenceModel,
    string ReferenceBios,int ReferenceSettings,DateTimeOffset InventoryFinishedUtc,DateTimeOffset EvaluatedUtc,
    FleetComplianceGroup[] Groups,FleetComplianceRow[] Results)
{
    public int Total=>Results.Length;
    public int Compliant=>Results.Count(r=>r.Status=="Compliant");
    public int NonCompliant=>Results.Count(r=>r.Status=="NonCompliant");
    public int NotApplicable=>Results.Count(r=>r.Status=="NotApplicable");
    public int Review=>Total-Compliant-NonCompliant-NotApplicable;
    public int ExitCode=>Status=="Compliant"?0:Status=="NonCompliant"?4:3;
    public string Scope=>"Offline comparison of observed values only; no live queries, write eligibility or firmware changes.";
}

public static class FleetCompliance
{
    public const int MaxDifferencesPerDevice=256;
    private const int MaxSettings=4096,MaxSettingChars=262144,MaxBatchBytes=128*1024*1024;

    private static bool Label(string? value)=>value is {Length:>0 and <=256}&&
        !string.IsNullOrWhiteSpace(value)&&!value.Any(char.IsControl)&&
        !value.Equals("Unknown",StringComparison.OrdinalIgnoreCase);
    private static string Display(string? value)=>Label(value)?value!:"Unknown";
    private static bool ValidSettings(Setting[]? settings)
    {
        if(settings is null||settings.Length is <1 or >MaxSettings)return false;
        long chars=0;
        foreach(var s in settings)
        {
            if(s is null||!Label(s.Name)||s.Value is null||s.Raw is null||
                s.Value.Length>16384||s.Raw.Length>16384||s.Value.Any(char.IsControl))
                return false;
            chars+=(long)s.Name.Length+s.Value.Length+s.Raw.Length;
            if(chars>3L*MaxSettingChars)return false;
        }
        return true;
    }
    private static bool Complete(Inventory? inventory)=>
        inventory is not null&&inventory.IsLenovo&&Label(inventory.Model)&&Label(inventory.BiosVersion)&&
        inventory.Warnings is {Length:0}&&ValidSettings(inventory.Settings);

    private static void ValidateBatch(RemoteBatchReport batch)
    {
        if(batch.Results is null||batch.Results.Length is <1 or >RemoteBatchInventory.MaxTargets||
            batch.StartedUtc==default||batch.FinishedUtc<batch.StartedUtc||
            batch.Results.Any(r=>r is null||!DirectoryInventoryPolicy.ValidFqdn(r.Target)||
                r.Status is not ("Complete" or "Partial" or "NotLenovo" or "IdentityMismatch" or "Unavailable" or "Blocked" or "NotStarted"))||
            batch.Results.Select(r=>r.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=batch.Results.Length)
            throw new InvalidDataException("Invalid fleet inventory or duplicate target identity.");
    }

    public static RemoteBatchReport LoadBatch(string path)
    {
        using var input=File.OpenRead(path);
        if(input.Length is <=0 or >MaxBatchBytes)
            throw new InvalidDataException("Inventory JSON is empty or exceeds 128 MiB. Export a smaller batch.");
        var batch=JsonSerializer.Deserialize<RemoteBatchReport>(input,Codec.Json)
            ??throw new InvalidDataException("Missing batch inventory.");
        ValidateBatch(batch);
        return batch;
    }

    public static FleetComplianceReport Compare(RemoteBatchReport batch,SmartProfile profile)
    {
        SmartProfiles.Validate(profile);
        if(!Label(profile.SourceModel)||!Label(profile.SourceBios))
            throw new InvalidDataException("Profile requires a known model and BIOS version.");
        return Evaluate(batch,"Profile",profile.Name,profile.SourceModel,profile.SourceBios,profile.Settings,false);
    }

    public static FleetComplianceReport Compare(RemoteBatchReport batch,Inventory reference)
    {
        if(!Complete(reference)||reference.Settings.Select(s=>s.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count()!=reference.Settings.Length)
            throw new InvalidDataException("A complete, unambiguous Lenovo reference snapshot is required.");
        return Evaluate(batch,"Snapshot","Reference snapshot",reference.Model,reference.BiosVersion,
            reference.Settings.Select(s=>new ProfileSetting(s.Name,s.Value)).ToArray(),true);
    }

    private static FleetComplianceReport Evaluate(RemoteBatchReport batch,string mode,string name,
        string model,string bios,ProfileSetting[] reference,bool includeExtras)
    {
        ValidateBatch(batch);
        var baseline=reference.ToDictionary(s=>s.Name,s=>s.Desired,StringComparer.Ordinal);
        FleetComplianceRow CompareDevice(RemoteInventoryReport row)
        {
            var current=row.Inventory;
            string observedModel=Display(current?.Model),observedBios=Display(current?.BiosVersion);
            FleetComplianceRow Empty(string status,string detail)=>new(row.Target,observedModel,observedBios,row.Status,
                status,detail,current?.CapturedAt,0,0,0,0,0,[]);
            if(row.Status=="NotLenovo"&&current is not null&&!current.IsLenovo&&Label(current.Manufacturer))
                return Empty("NotApplicable","Observed manufacturer is not Lenovo.");
            if(row.Status!="Complete"||!Complete(current))
                return Empty("NotEvaluated","Complete valid Lenovo inventory is unavailable.");
            if(!model.Equals(current!.Model,StringComparison.OrdinalIgnoreCase))
                return Empty("ReviewModel","Different machine model; no compliance inferred.");
            if(!bios.Equals(current.BiosVersion,StringComparison.OrdinalIgnoreCase))
                return Empty("ReviewBios","Different BIOS revision; use a separately reviewed reference.");
            // Exact names and values are case-sensitive. Case-colliding
            // firmware names are ambiguous, never silently normalized.
            var exact=current.Settings.GroupBy(s=>s.Name,StringComparer.Ordinal)
                .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
            var folded=current.Settings.GroupBy(s=>s.Name,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.OrdinalIgnoreCase);
            var differences=new List<FleetSettingDifference>();
            int matched=0,changed=0,missing=0,extra=0,ambiguous=0;
            void Difference(string setting,string status,string? expected,string? actual)
            {
                if(differences.Count<MaxDifferencesPerDevice)
                    differences.Add(new(setting,status,expected,actual));
            }
            foreach(var entry in baseline.OrderBy(p=>p.Key,StringComparer.Ordinal))
            {
                if(folded.GetValueOrDefault(entry.Key)>1)
                {
                    ambiguous++;Difference(entry.Key,"Ambiguous",entry.Value,null);continue;
                }
                if(!exact.TryGetValue(entry.Key,out var values))
                {
                    missing++;Difference(entry.Key,"Missing",entry.Value,null);continue;
                }
                string actual=values[0].Value;
                if(actual.Equals(entry.Value,StringComparison.Ordinal)){matched++;continue;}
                changed++;Difference(entry.Key,"Changed",entry.Value,actual);
            }
            if(includeExtras)
                foreach(var entry in exact.OrderBy(p=>p.Key,StringComparer.Ordinal))
                {
                    if(baseline.ContainsKey(entry.Key))continue;
                    if(folded[entry.Key]>1)
                    {ambiguous++;Difference(entry.Key,"Ambiguous",null,null);}
                    else {extra++;Difference(entry.Key,"Extra",null,entry.Value[0].Value);}
                }
            string status=missing>0||ambiguous>0?"ReviewSettings":changed>0||extra>0?"NonCompliant":"Compliant";
            string detail=status=="Compliant"?"All reference settings match exactly.":
                status=="ReviewSettings"?"Missing or ambiguous names require review; no write eligibility inferred.":
                "Observed values differ from the reference.";
            return new(row.Target,observedModel,observedBios,row.Status,status,detail,current.CapturedAt,
                matched,changed,missing,extra,ambiguous,differences.ToArray());
        }
        var rows=batch.Results.Select(CompareDevice).ToArray();
        var groups=rows.GroupBy(r=>(Model:r.Model.ToUpperInvariant(),Bios:r.Bios.ToUpperInvariant()))
            .Select(g=>new FleetComplianceGroup(g.First().Model,g.First().Bios,g.Count(),
                g.Count(r=>r.Status=="Compliant"),g.Count(r=>r.Status=="NonCompliant"),
                g.Count(r=>r.Status is not ("Compliant" or "NonCompliant" or "NotApplicable")),
                g.Count(r=>r.Status=="NotApplicable")))
            .OrderBy(g=>g.Model,StringComparer.OrdinalIgnoreCase).ThenBy(g=>g.Bios,StringComparer.OrdinalIgnoreCase).ToArray();
        int comparable=rows.Count(r=>r.Status is "Compliant" or "NonCompliant");
        string status=comparable==0?"NoComparableDevices":
            rows.Any(r=>r.Status is not ("Compliant" or "NonCompliant" or "NotApplicable"))?"ReviewRequired":
            rows.Any(r=>r.Status=="NonCompliant")?"NonCompliant":"Compliant";
        return new(status,mode,name,model,bios,reference.Length,batch.FinishedUtc,DateTimeOffset.UtcNow,groups,rows);
    }
}
