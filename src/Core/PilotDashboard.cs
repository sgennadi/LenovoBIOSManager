using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record PilotDashboardRow(string Sha256,string Source,string Kind,string ApplicationVersion,
    DateTimeOffset CapturedUtc,string Status,string Context,string? Model,string? Bios,string Details);
public sealed record PilotDashboardGroup(string Model,string Bios,int Reports,int Observed,int NeedsReview);
public sealed record PilotDashboardIssue(string Source,string Reason);
public sealed record PilotDashboardSnapshot(DateTimeOffset ImportedUtc,PilotDashboardRow[] Reports,
    PilotDashboardGroup[] Models,PilotDashboardIssue[] Issues,int Duplicates,bool Truncated)
{
    public int HardwareReports=>Reports.Count(r=>r.Kind=="Hardware");
    public int DomainReports=>Reports.Count(r=>r.Kind=="Domain");
    public int Observed=>Reports.Count(r=>r.Status=="Observed");
    public int NeedsReview=>Reports.Length-Observed;
    public string Acceptance=>"ManualReviewRequired";
    public string Scope=>"Unsigned imported observations, not unique computers, authenticated evidence, stable approval or authorization to write. Hardware and domain reports are not correlated.";
    public int ExitCode=>Reports.Length==0||Issues.Length>0||Truncated||NeedsReview>0?3:0;
}

public static class PilotDashboard
{
    public const int MaxFiles=1000,MaxBytes=64*1024;
    private static readonly string[] HardwareFields=["SchemaVersion","ApplicationVersion","OsVersion","Architecture","Elevated",
        "CapturedAt","Status","IsLenovo","Model","ProductName","SystemFamily","BiosVersion","PasswordState","SettingCount","WarningCount",
        "ObservedKnownClasses","Choices","ReviewReasons","Scope","ExitCode"];
    private static readonly string[] DomainFields=["SchemaVersion","ApplicationVersion","CapturedUtc","IdentityContext","Status","Plan",
        "LocalIdentity","Directory","SmbRead","SmbAuthentication","SmbEncryption","SmbWriteAndIsolation","Scope","ExitCode"];
    private static readonly string[] ChoiceFields=["Setting","Status","ChoiceCount","CurrentValueReported"];
    private static readonly string[] Classes=["Lenovo_BiosSetting","Lenovo_GetBiosSelections","Lenovo_SetBiosSetting",
        "Lenovo_SaveBiosSettings","Lenovo_BiosPasswordSettings","Lenovo_WmiOpcodeInterface","Lenovo_SetBiosPassword",
        "Lenovo_DiscardBiosSettings","Lenovo_LoadDefaultSettings"];
    private static readonly string[] Reasons=["InventoryReadFailed","NonLenovoManufacturer","ManufacturerUnavailable","IdentityIncomplete",
        "InventoryWarnings","SettingsUnavailable","PasswordStateUncertain","AmbiguousSettingNames","SelectionApiUnavailable",
        "NoPilotSettingObserved","SelectionEvidenceIncomplete"];
    private static void Require(bool condition,string reason)
    {
        if(!condition)throw new InvalidDataException(reason);
    }
    private static void Fields(JsonElement element,string[] expected)
    {
        Require(element.ValueKind==JsonValueKind.Object,"Expected report object.");
        var actual=element.EnumerateObject().Select(p=>p.Name).ToArray();
        Require(actual.Length==expected.Length&&actual.Distinct(StringComparer.Ordinal).Count()==actual.Length&&
            actual.All(n=>expected.Contains(n,StringComparer.Ordinal)),"Missing, duplicate or unsupported report fields.");
    }
    private static bool Safe(string? value,int max=128)=>value is {Length:>0}&&value.Length<=max&&
        !string.IsNullOrWhiteSpace(value)&&!value.Any(char.IsControl);
    private static bool Optional(string? value)=>value is null||Safe(value);
    private static bool Timestamp(DateTimeOffset time,DateTimeOffset now)=>time>DateTimeOffset.UnixEpoch&&time<=now.AddMinutes(5);
    private static bool FixedSet(string[]? values,string[] allowed)=>values is not null&&values.Length<=allowed.Length&&
        values.Distinct(StringComparer.Ordinal).Count()==values.Length&&values.All(v=>allowed.Contains(v,StringComparer.Ordinal));

    public static PilotDashboardRow Decode(byte[] bytes,string source,DateTimeOffset now)
    {
        Require(bytes.Length is >0 and <=MaxBytes,"Report size outside limit.");
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});
        var root=doc.RootElement;
        Require(root.ValueKind==JsonValueKind.Object,"Expected report object.");
        bool hardware=root.TryGetProperty("CapturedAt",out _);
        Fields(root,hardware?HardwareFields:DomainFields);
        Require(root.GetProperty("SchemaVersion").TryGetInt32(out int schema)&&schema==1,"Unsupported pilot schema.");
        string sha=Convert.ToHexString(SHA256.HashData(bytes));
        if(hardware)
        {
            var r=root.Deserialize<PilotEvidenceReport>(Codec.Json)??throw new InvalidDataException("Empty hardware report.");
            Require(ApplicationUpdates.ValidVersion(r.ApplicationVersion)&&Timestamp(r.CapturedAt,now)&&
                Version.TryParse(r.OsVersion,out _)&&Safe(r.OsVersion,40)&&
                r.Architecture is "X86" or "X64" or "Arm" or "Arm64" or "Wasm" or "S390x" or "LoongArch64" or "Ppc64le" or "RiscV64"&&
                Optional(r.Model)&&Optional(r.ProductName)&&Optional(r.SystemFamily)&&Optional(r.BiosVersion)&&
                r.SettingCount is null or >=0 and <=100000&&r.WarningCount is null or >=0 and <=100000&&
                FixedSet(r.ObservedKnownClasses,Classes)&&FixedSet(r.ReviewReasons,Reasons)&&r.Choices is not null&&r.Choices.Length<=Policy.PilotSettingCount,
                "Invalid hardware evidence fields.");
            var choiceElements=root.GetProperty("Choices");
            foreach(var item in choiceElements.EnumerateArray())Fields(item,ChoiceFields);
            foreach(var c in r.Choices!)
                Require(c is not null&&c.Setting is not null&&Policy.IsPilotSetting(c.Setting)&&
                    (c.Status=="Observed"?c.ChoiceCount is >0 and <=100000&&c.CurrentValueReported.HasValue:
                        c.Status is "Ambiguous" or "Unavailable" or "NotTested"&&c.ChoiceCount is null&&c.CurrentValueReported is null),
                    "Invalid choice evidence.");
            Require(r.Choices!.Select(c=>c.Setting).Distinct(StringComparer.Ordinal).Count()==r.Choices.Length,"Duplicate choice evidence.");
            bool observed=r.IsLenovo==true&&Safe(r.Model)&&Safe(r.BiosVersion)&&r.SettingCount is >0&&r.WarningCount==0&&
                r.PasswordState is not null&&!PasswordDecoder.Decode(r.PasswordState).Ambiguous&&
                r.ObservedKnownClasses.Contains("Lenovo_BiosSetting")&&r.ObservedKnownClasses.Contains("Lenovo_GetBiosSelections")&&
                r.ReviewReasons.Length==0&&r.Choices.Length>0&&r.Choices.All(c=>c.Status=="Observed"&&c.CurrentValueReported==true);
            bool coherent=r.Status switch
            {
                "Observed"=>observed,
                "ReviewRequired"=>r.IsLenovo==true&&r.ReviewReasons.Length>0&&!observed,
                "NotLenovo"=>r.IsLenovo==false&&r.ReviewReasons.SequenceEqual(new[]{"NonLenovoManufacturer"}),
                "Unavailable"=>r.IsLenovo is null&&r.ReviewReasons.Length==1&&r.ReviewReasons[0] is "InventoryReadFailed" or "ManufacturerUnavailable",
                _=>false
            };
            if(r.IsLenovo!=true)coherent&=r.Model is null&&r.ProductName is null&&r.SystemFamily is null&&r.BiosVersion is null&&
                r.PasswordState is null&&r.SettingCount is null&&r.Choices.Length==0&&r.ObservedKnownClasses.Length==0;
            Require(coherent&&root.GetProperty("ExitCode").TryGetInt32(out int code)&&code==r.ExitCode,"Contradictory hardware status.");
            return new(sha,source,"Hardware",r.ApplicationVersion,r.CapturedAt,r.Status,r.Elevated?"Elevated":"Standard",
                r.Model,r.BiosVersion,r.ReviewReasons.Length==0?"Read-only observations completed.":string.Join("; ",r.ReviewReasons));
        }
        var d=root.Deserialize<DomainPilotReport>(Codec.Json)??throw new InvalidDataException("Empty domain report.");
        Require(ApplicationUpdates.ValidVersion(d.ApplicationVersion)&&Timestamp(d.CapturedUtc,now)&&
            d.IdentityContext is "LocalSystem" or "CurrentWindowsIdentity"&&
            root.GetProperty("SmbAuthentication").GetString()=="NotVerified"&&root.GetProperty("SmbEncryption").GetString()=="NotVerified"&&
            root.GetProperty("SmbWriteAndIsolation").GetString()=="NotTested","Invalid domain evidence fields.");
        // Each allowed tuple is a terminal path in DomainPilotEvidence.
        bool system=d.IdentityContext=="LocalSystem";
        bool valid=d switch
        {
            {Status:"Blocked",Plan:"Rejected",LocalIdentity:"NotTested",Directory:"NotTested",SmbRead:"NotTested"}=>true,
            {Status:"Blocked",Plan:"Validated",LocalIdentity:"DomainMismatch",Directory:"NotTested",SmbRead:"NotTested"}=>true,
            {Status:"Blocked",Plan:"Validated",LocalIdentity:"MatchedRoster",Directory:"AccountMismatch",SmbRead:"NotTested"}=>true,
            {Status:"NotTargeted",Plan:"Validated",LocalIdentity:"NotDomainJoined" or "NotInRoster",Directory:"NotTested",SmbRead:"NotTested"}=>true,
            {Status:"ReviewRequired",Plan:"Validated",LocalIdentity:"Unavailable",Directory:"NotTested",SmbRead:"NotTested"}=>true,
            {Status:"ReviewRequired",Plan:"Validated",LocalIdentity:"MatchedRoster",Directory:"Unavailable",SmbRead:"NotTested"}=>true,
            {Status:"ReviewRequired",Plan:"Validated",LocalIdentity:"MatchedRoster",Directory:"AccountMatched",SmbRead:"RequiresLocalSystem"}=>!system,
            {Status:"ReviewRequired",Plan:"Validated",LocalIdentity:"MatchedRoster",Directory:"AccountMatched",SmbRead:"Unavailable"}=>system,
            {Status:"Observed",Plan:"Validated",LocalIdentity:"MatchedRoster",Directory:"AccountMatched",SmbRead:"OwnFolderReadable"}=>system,
            _=>false
        };
        Require(valid&&root.GetProperty("ExitCode").TryGetInt32(out int domainCode)&&domainCode==d.ExitCode,"Contradictory domain status.");
        return new(sha,source,"Domain",d.ApplicationVersion,d.CapturedUtc,d.Status,d.IdentityContext,null,null,
            d.Plan+" / "+d.LocalIdentity+" / "+d.Directory+" / "+d.SmbRead);
    }

    public static PilotDashboardSnapshot Import(string directory,DateTimeOffset now,CancellationToken token=default)
    {
        var folder=new DirectoryInfo(Path.GetFullPath(directory));
        if(!folder.Exists||(folder.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Existing non-reparse report folder required.");
        var rows=new List<PilotDashboardRow>();var issues=new List<PilotDashboardIssue>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        int scanned=0,duplicates=0;bool truncated=false;
        foreach(var file in folder.EnumerateFiles("*.json",SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            if(++scanned>MaxFiles){truncated=true;break;}
            try
            {
                if((file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new InvalidDataException("Redirected or offline report.");
                using var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length is <=0 or >MaxBytes)throw new InvalidDataException("Report size outside limit.");
                byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
                if(input.ReadByte()!=-1)throw new InvalidDataException("Report grew while reading.");
                var row=Decode(bytes,file.Name,now);
                if(!seen.Add(row.Sha256)){duplicates++;continue;}
                rows.Add(row);
            }
            catch(InvalidDataException ex){issues.Add(new(file.Name,ex.Message));}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
            {issues.Add(new(file.Name,ex.GetType().Name));}
        }
        token.ThrowIfCancellationRequested();
        var reports=rows.OrderByDescending(r=>r.CapturedUtc).ThenBy(r=>r.Sha256,StringComparer.Ordinal).ToArray();
        var models=reports.Where(r=>r.Kind=="Hardware"&&r.Model is not null&&r.Bios is not null)
            .GroupBy(r=>(Model:r.Model!,Bios:r.Bios!))
            .Select(g=>new PilotDashboardGroup(g.Key.Model,g.Key.Bios,g.Count(),g.Count(r=>r.Status=="Observed"),
                g.Count(r=>r.Status!="Observed"))).OrderBy(g=>g.Model,StringComparer.Ordinal).ThenBy(g=>g.Bios,StringComparer.Ordinal).ToArray();
        return new(now,reports,models,issues.OrderBy(i=>i.Source,StringComparer.Ordinal).ToArray(),duplicates,truncated);
    }
}
