using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoBiosManager.Core;

public sealed record PilotAcceptanceCase(string Id,string Requirement);
public sealed record PilotAcceptanceItem(string Id,string Outcome,DateTimeOffset? TestedUtc,string? Environment,
    string? Notes,string[] EvidenceSha256);
public sealed record PilotAcceptanceManifest(int SchemaVersion,string TestedVersion,string TestedZipSha256,
    DateTimeOffset CreatedUtc,PilotAcceptanceItem[] Items);
public sealed record PilotAcceptanceRow(string Id,string Requirement,string Outcome,string EvidenceStatus);
public sealed record PilotAcceptanceReview(string TestedVersion,string TestedZipSha256,string ManifestSha256,
    PilotAcceptanceRow[] Items)
{
    public int Passed=>Items.Count(x=>x.Outcome=="Pass");
    public int Failed=>Items.Count(x=>x.Outcome=="Fail");
    public int NotTested=>Items.Count(x=>x.Outcome=="NotTested");
    public int EvidenceVerified=>Items.Count(x=>x.EvidenceStatus=="BytesMatched");
    public string Status=>Failed>0?"FailuresRecorded":NotTested>0?"Incomplete":EvidenceVerified!=Items.Length?
        "EvidenceIncomplete":"ReadyForManualReview";
    public string Acceptance=>"ManualReviewRequired";
    public string Scope=>"Manual claims and local evidence byte checks only; not authenticity, hardware attestation, stable approval or authorization to write.";
    public int ExitCode=>Status=="ReadyForManualReview"?0:3;
}

public static class PilotAcceptance
{
    public const int MaxManifestBytes=128*1024;
    public const long MaxEvidenceBytes=8L*1024*1024;
    public const int MaxEvidencePerCase=3;
    private static readonly PilotAcceptanceCase[] Cases=[
        new("ThinkCentre","Physical ThinkCentre inventory, WMI capabilities, supported selections and profile comparison."),
        new("ThinkPad","Physical ThinkPad inventory, WMI capabilities, supported selections and profile comparison."),
        new("ThinkStation","Physical ThinkStation inventory, WMI capabilities, supported selections and profile comparison."),
        new("BiosSettings","Controlled allowed setting change, exact readback and recovery/reboot behavior; password prerequisites reviewed."),
        new("Display","Real 100%, 150%, 200% OS DPI, readable controls, themes and restart preferences."),
        new("Catalog","Exact machine type and source/target BIOS; vendor package, signer pins and prerequisites reviewed."),
        new("WinPE","Recoverable physical WinPE boot, Secure Boot, BitLocker recovery readiness and original boot configuration restored."),
        new("FirmwareUpdate","Single approved pilot firmware update; exact before/after BIOS, vendor outcome, reboot and recovery evidence."),
        new("Directory","Live authenticated DC/Kerberos LDAP and exact computer SID; missing, disabled and replaced accounts rejected."),
        new("SmbIdentity","Live server-side machine-account authentication, exact own report path, SMB 3.x and encryption."),
        new("ClientIsolation","Two real domain clients: own delivery permitted, sibling/root access denied, share/NTFS rights checked."),
        new("ReportingTask","Actual reporting-only SYSTEM task, action, ACL, history and expiration reviewed."),
        new("OutageRecovery","Isolated client outage preserves pending files; reconnect and idempotent delivery verified."),
        new("Dashboards","Missing/stale/conflicting/observed reports, import limits, filters and exports reviewed."),
        new("ApplicationUpdate","Approved application ZIP staged, switched and manually rolled back without altering existing tasks.")
    ];
    public static PilotAcceptanceCase[] RequiredCases()=>Cases.ToArray();
    private static bool Safe(string? value,int max)=>value is {Length:>0}&&value.Length<=max&&
        !string.IsNullOrWhiteSpace(value)&&!value.Any(char.IsControl);
    private static void Require(bool condition,string reason)
    {
        if(!condition)throw new InvalidDataException(reason);
    }
    private static void Fields(JsonElement obj,params string[] expected)
    {
        Require(obj.ValueKind==JsonValueKind.Object,"Expected acceptance object.");
        var names=obj.EnumerateObject().Select(p=>p.Name).ToArray();
        Require(names.Length==expected.Length&&names.Distinct(StringComparer.Ordinal).Count()==names.Length&&
            names.All(n=>expected.Contains(n,StringComparer.Ordinal)),"Missing, duplicate or unsupported acceptance fields.");
    }
    private static void Pins(string version,string zip)
    {
        Require(ApplicationUpdates.ValidVersion(version)&&WimReadiness.IsSha256(zip),
            "Exact tested application version and independently reviewed ZIP SHA-256 required.");
    }
    public static PilotAcceptanceManifest Create(string version,string zip,DateTimeOffset now)
    {
        Pins(version,zip);
        return new(1,version,zip.ToUpperInvariant(),now,Cases.Select(c=>
            new PilotAcceptanceItem(c.Id,"NotTested",null,null,null,[])).ToArray());
    }
    public static void Validate(PilotAcceptanceManifest manifest,string version,string zip,DateTimeOffset now)
    {
        Pins(version,zip);
        Require(manifest.SchemaVersion==1&&manifest.TestedVersion==version&&
            string.Equals(manifest.TestedZipSha256,zip,StringComparison.OrdinalIgnoreCase)&&
            manifest.CreatedUtc>DateTimeOffset.UnixEpoch&&manifest.CreatedUtc<=now,
            "Acceptance schema, tested package or creation time differs.");
        Require(manifest.Items is not null&&manifest.Items.Length==Cases.Length&&
            manifest.Items.All(i=>i is not null)&&
            manifest.Items.Select(i=>i.Id).Distinct(StringComparer.Ordinal).Count()==Cases.Length&&
            Cases.All(c=>manifest.Items.Any(i=>i.Id==c.Id)),"Exactly one entry per required acceptance case is needed.");
        foreach(var item in manifest.Items!)
        {
            Require(item.EvidenceSha256 is not null&&item.EvidenceSha256.Length<=MaxEvidencePerCase&&
                item.EvidenceSha256.All(WimReadiness.IsSha256)&&
                item.EvidenceSha256.Distinct(StringComparer.OrdinalIgnoreCase).Count()==item.EvidenceSha256.Length,
                "Invalid or duplicate evidence digest.");
            if(item.Outcome=="NotTested")
            {
                Require(item.TestedUtc is null&&item.Environment is null&&item.Notes is null&&item.EvidenceSha256!.Length==0,
                    "NotTested must not contain claimed results.");
            }
            else
            {
                Require(item.Outcome is "Pass" or "Fail"&&item.TestedUtc is DateTimeOffset tested&&
                    tested>DateTimeOffset.UnixEpoch&&tested<=now&&Safe(item.Environment,256)&&Safe(item.Notes,2048)&&
                    item.EvidenceSha256!.Length>0,"Pass/Fail requires actual test time, environment, notes and evidence digest.");
            }
        }
    }
    public static PilotAcceptanceManifest Decode(byte[] bytes,string version,string zip,DateTimeOffset now)
    {
        Require(bytes.Length is >0 and <=MaxManifestBytes,"Acceptance manifest size outside limit.");
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=10});
        Fields(doc.RootElement,"SchemaVersion","TestedVersion","TestedZipSha256","CreatedUtc","Items");
        foreach(var item in doc.RootElement.GetProperty("Items").EnumerateArray())
            Fields(item,"Id","Outcome","TestedUtc","Environment","Notes","EvidenceSha256");
        var manifest=doc.RootElement.Deserialize<PilotAcceptanceManifest>(Codec.Json)??
            throw new InvalidDataException("Empty acceptance manifest.");
        Validate(manifest,version,zip,now);
        return manifest;
    }
    public static string SaveNew(string path,PilotAcceptanceManifest manifest,DateTimeOffset now)
    {
        Validate(manifest,manifest.TestedVersion,manifest.TestedZipSha256,now);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,Codec.Json);
        Require(bytes.Length<=MaxManifestBytes,"Acceptance manifest size outside limit.");
        var file=new FileInfo(Path.GetFullPath(path));RequireFolder(file.Directory!);
        using var output=new FileStream(file.FullName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(bytes);output.Flush(true);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    private static void RequireRegular(FileSystemInfo info)
    {
        if(!info.Exists||(info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Existing non-redirected local evidence required.");
    }
    private static void RequireFolder(DirectoryInfo folder)
    {
        // Reject remote/device paths before touching the filesystem. The local
        // workspace must be trusted; this is not a sandbox against concurrent changes.
        if(OperatingSystem.IsWindows())
        {
            string root=folder.Root.FullName;
            if(root.Length!=3||!char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!='\\'||
                new DriveInfo(root).DriveType!=DriveType.Fixed)
                throw new InvalidDataException("Fixed local evidence workspace required.");
        }
        for(DirectoryInfo? d=folder;d is not null;d=d.Parent)RequireRegular(d);
    }
    private static byte[] ReadLocal(string path,long max)
    {
        var file=new FileInfo(Path.GetFullPath(path));
        RequireFolder(file.Directory!);RequireRegular(file);
        using var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
        Require(input.Length>0&&input.Length<=max,"Local evidence or manifest size outside limit.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
        Require(input.ReadByte()==-1,"Local file grew while reading.");
        return bytes;
    }
    public static (PilotAcceptanceManifest Manifest,string Sha256) Load(string manifestPath,string version,string zip,DateTimeOffset now)
    {
        byte[] bytes=ReadLocal(manifestPath,MaxManifestBytes);
        return (Decode(bytes,version,zip,now),Convert.ToHexString(SHA256.HashData(bytes)));
    }
    // Explicitly selected, already redacted local evidence only. The same
    // bytes are hashed and copied; existing content is never replaced.
    public static string StageEvidence(string source,string evidenceDirectory)
    {
        byte[] bytes=ReadLocal(source,MaxEvidenceBytes);
        string digest=Convert.ToHexString(SHA256.HashData(bytes));
        var folder=new DirectoryInfo(Path.GetFullPath(evidenceDirectory));RequireFolder(folder);
        string path=Path.Combine(folder.FullName,digest+".evidence");
        if(File.Exists(path))
        {
            if(!bytes.AsSpan().SequenceEqual(ReadLocal(path,MaxEvidenceBytes)))
                throw new InvalidDataException("Existing evidence differs; no replacement attempted.");
            return digest;
        }
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(bytes);output.Flush(true);
        return digest;
    }
    public static PilotAcceptanceReview Check(string manifestPath,string version,string zip,string evidenceDirectory,
        DateTimeOffset now,CancellationToken token=default)
    {
        var loaded=Load(manifestPath,version,zip,now);
        var manifest=loaded.Manifest;
        var folder=new DirectoryInfo(Path.GetFullPath(evidenceDirectory));RequireFolder(folder);
        var checkedEvidence=new Dictionary<string,bool>(StringComparer.Ordinal);
        bool Verify(string digest)
        {
            token.ThrowIfCancellationRequested();
            digest=digest.ToUpperInvariant();
            if(checkedEvidence.TryGetValue(digest,out bool known))return known;
            bool matched=false;
            try
            {
                var item=new FileInfo(Path.Combine(folder.FullName,digest+".evidence"));
                RequireRegular(item);
                using var input=new FileStream(item.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length is >0 and <=MaxEvidenceBytes)
                {
                    byte[] data=new byte[(int)input.Length];input.ReadExactly(data);
                    matched=input.ReadByte()==-1&&Convert.ToHexString(SHA256.HashData(data))==digest;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {matched=false;}
            checkedEvidence.Add(digest,matched);
            return matched;
        }
        var rows=new List<PilotAcceptanceRow>();
        foreach(var c in Cases)
        {
            token.ThrowIfCancellationRequested();
            var item=manifest.Items.Single(i=>i.Id==c.Id);
            bool verified=true;
            foreach(string digest in item.EvidenceSha256)verified&=Verify(digest);
            rows.Add(new(c.Id,c.Requirement,item.Outcome,item.Outcome=="NotTested"?"NotTested":
                verified?"BytesMatched":"MissingOrChanged"));
        }
        return new(manifest.TestedVersion,manifest.TestedZipSha256.ToUpperInvariant(),
            loaded.Sha256,rows.ToArray());
    }
}
