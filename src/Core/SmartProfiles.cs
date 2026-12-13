using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record ProfileSetting(string Name,string Desired);
public sealed record SmartProfile(int Schema,string Name,string SourceModel,string SourceBios,ProfileSetting[] Settings);
public sealed record ProfilePlanRow(string Name,string Desired,string? Current,string Status,string Detail);
public sealed record SmartProfilePlan(string Profile,string SourceModel,string SourceBios,string TargetModel,string TargetBios,
    bool SameModelAndBios,ProfilePlanRow[] Rows)
{
    public string AuthorizationMode { get; init; } = "PasswordFree";
    public bool AllMatched=>Rows.Length>0&&Rows.All(r=>r.Status=="Matched");
    public string Scope=>"Read-only plan. No BIOS settings are staged or saved.";
}
public static class SmartProfiles
{
    private const int MaxEntries=64;
    private static bool Label(string? s)=>s is {Length:>0 and <=256}&&!string.IsNullOrWhiteSpace(s)&&!s.Any(char.IsControl);
    private static bool Token(string? s)=>s is {Length:>0 and <=256}&&Policy.IsSafeToken(s);
    public static void Validate(SmartProfile p)
    {
        if(p.Schema!=1||!Label(p.Name)||!Label(p.SourceModel)||!Label(p.SourceBios)||
            p.Settings is null||p.Settings.Length is <1 or >MaxEntries||
            p.Settings.Any(s=>s is null||!Token(s.Name)||!Token(s.Desired)||!Policy.IsPermittedValue(s.Name,s.Desired))||
            p.Settings.Select(s=>s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=p.Settings.Length)
            throw new InvalidDataException("Invalid profile schema, unsupported setting, or duplicate name.");
    }
    private static bool CompleteSource(Inventory source)=>source.IsLenovo&&source.Warnings.Length==0&&
        Label(source.Model)&&Label(source.BiosVersion)&&source.Model!="Unknown"&&source.BiosVersion!="Unknown";

    // Shared read-only capture candidates for local and remote inventories.
    // An ambiguous name never becomes a baseline, even if its value matches.
    public static Setting[] CaptureCandidates(Inventory source)=>!CompleteSource(source)?[]:
        source.Settings.GroupBy(s=>s.Name,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1).Select(g=>g.Single())
            .Where(s=>Token(s.Name)&&Token(s.Value)&&Policy.IsPermittedValue(s.Name,s.Value))
            .OrderBy(s=>s.Name,StringComparer.Ordinal).ToArray();

    public static SmartProfile Capture(Inventory source,string label,IEnumerable<string> names)
    {
        if(!CompleteSource(source))
            throw new InvalidDataException("Complete Lenovo inventory required for capture.");
        var selected=new List<ProfileSetting>();
        foreach(var name in names)
        {
            if(selected.Count>=MaxEntries||!Policy.IsPilotSetting(name))
                throw new InvalidDataException("Only the preview allow-list is supported.");
            var rows=source.Settings.Where(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(rows.Length!=1||rows[0].Name!=name)throw new InvalidDataException("Missing or ambiguous source setting.");
            selected.Add(new(name,rows[0].Value));
        }
        var profile=new SmartProfile(1,label,source.Model,source.BiosVersion,selected.ToArray());
        Validate(profile);return profile;
    }
    public static SmartProfile Load(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is <=0 or >1048576)throw new InvalidDataException("Invalid profile file size.");
        var profile=JsonSerializer.Deserialize<SmartProfile>(stream,Codec.Json)
            ??throw new InvalidDataException("Profile missing.");
        Validate(profile);return profile;
    }
    public static void Save(string path,SmartProfile profile)
    {
        Validate(profile);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(stream,profile,Codec.Json);
        stream.Flush(true);
    }
    public static SmartProfilePlan Plan(SmartProfile profile,Inventory target,Func<string,string[]> readSelections,bool withSvp=false)
    {
        Validate(profile);
        bool complete=target.IsLenovo&&target.Warnings.Length==0&&target.Settings.Length>0&&
            Label(target.Model)&&Label(target.BiosVersion)&&target.Model!="Unknown"&&target.BiosVersion!="Unknown";
        bool same=complete&&string.Equals(profile.SourceModel,target.Model,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(profile.SourceBios,target.BiosVersion,StringComparison.OrdinalIgnoreCase);
        string? ValidateChange(Change change,string[] choices)=>withSvp?
            AuthenticatedSettings.Validate(target,change,choices):Policy.Validate(target,change,choices);
        var results=new List<ProfilePlanRow>();
        foreach(var setting in profile.Settings)
        {
            ProfilePlanRow Row(string status,string detail,string? current=null)=>new(setting.Name,setting.Desired,current,status,detail);
            if(!complete){results.Add(Row("Blocked","Incomplete or non-Lenovo target inventory."));continue;}
            var rows=target.Settings.Where(s=>s.Name.Equals(setting.Name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(rows.Length>1){results.Add(Row("Ambiguous","Multiple case-insensitive setting records."));continue;}
            if(rows.Length==0||rows[0].Name!=setting.Name){results.Add(Row("Missing","Exact setting name not present; no guessed aliases."));continue;}
            string current=rows[0].Value;
            if(current==setting.Desired){results.Add(Row("Matched","Exact observed value.",current));continue;}
            if(!same){results.Add(Row("ReviewModel","Different model or firmware; no write eligibility inferred.",current));continue;}
            var change=new Change(setting.Name,current,setting.Desired);
            var reason=ValidateChange(change,[setting.Desired]);
            if(reason is not null){results.Add(Row("Blocked",reason,current));continue;}
            try
            {
                reason=ValidateChange(change,readSelections(setting.Name));
                results.Add(reason is null?Row("PilotCandidate","Exact firmware selection; requires explicit confirmation and fresh validation.",current):
                    Row("UnsupportedValue",reason,current));
            }
            catch(Exception ex){results.Add(Row("Unavailable","Selection query failed ("+ex.GetType().Name+").",current));}
        }
        return new SmartProfilePlan(profile.Name,profile.SourceModel,profile.SourceBios,target.Model,target.BiosVersion,same,results.ToArray())
        { AuthorizationMode=withSvp?"ExistingSVP":"PasswordFree" };
    }
}
