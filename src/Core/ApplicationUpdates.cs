using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LenovoBiosManager.Core;

public sealed record ApplicationRelease(string Tag,string Version,bool Preview,string ReleaseUrl,
    string? AssetName,string? AssetUrl,long? AssetBytes,string? PublishedSha256);
public sealed record ApplicationUpdateReport(string Status,string CurrentVersion,string Channel,string Message,ApplicationRelease? Release=null)
{
    public string Scope=>"Application release discovery only; no download, installation, firmware operation or trusted approval.";
    public int ExitCode=>Status=="Unavailable"?2:0;
}

public static class ApplicationUpdates
{
    public const string Repository="sgennadi/LenovoBIOSManager";
    public const string Feed="https://api.github.com/repos/"+Repository+"/releases?per_page=30";
    public const long MaxAssetBytes=1024L*1024*1024;
    private const int MaxMetadata=4*1024*1024;
    private static readonly Regex VersionPattern=new(
        @"\A(?:v)?(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-(preview|rc)\.([1-9][0-9]{0,8}))?\z",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    private sealed record ReleaseVersion(int Major,int Minor,int Patch,int Rank,int Iteration):IComparable<ReleaseVersion>
    {
        public int CompareTo(ReleaseVersion? other)
        {
            if(other is null)return 1;
            return (Major,Minor,Patch,Rank,Iteration).CompareTo((other.Major,other.Minor,other.Patch,other.Rank,other.Iteration));
        }
    }
    private static ReleaseVersion? Parse(string? value)
    {
        if(value is null||value.Length>64)return null;
        var m=VersionPattern.Match(value);
        if(!m.Success)return null;
        int N(int i)=>int.Parse(m.Groups[i].Value,CultureInfo.InvariantCulture);
        return new(N(1),N(2),N(3),m.Groups[4].Value switch{"preview"=>0,"rc"=>1,_=>2},m.Groups[5].Success?N(5):0);
    }
    public static bool ValidVersion(string? version)=>version is not null&&!version.StartsWith('v')&&Parse(version) is not null;
    public static bool IsNewer(string candidate,string current)=>ValidVersion(candidate)&&ValidVersion(current)&&
        Parse(candidate)!.CompareTo(Parse(current))>0;
    public static string CurrentVersion(Assembly assembly)
    {
        string? value=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string version=value?.Split('+')[0]??"";
        if(Parse(version) is null)throw new InvalidDataException("Unsupported application version.");
        return version;
    }
    private static string? Str(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&
        value.ValueKind==JsonValueKind.String?value.GetString():null;
    private static bool? Bool(JsonElement e,string name)=>e.TryGetProperty(name,out var value)?value.ValueKind switch
        {JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null}:null;

    public static ApplicationUpdateReport Review(string current,string channel,ReadOnlyMemory<byte> metadata)
    {
        var installed=Parse(current)??throw new ArgumentException("Supported installed version required.");
        if(channel is not ("stable" or "preview"))throw new ArgumentException("Select stable or preview.");
        if(metadata.Length is <=0 or >MaxMetadata)throw new InvalidDataException("Invalid release metadata size.");
        using var doc=JsonDocument.Parse(metadata,new JsonDocumentOptions{MaxDepth=32});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array||doc.RootElement.GetArrayLength()>30)
            throw new InvalidDataException("Unexpected GitHub release response.");
        var candidates=new List<(ReleaseVersion Key,ApplicationRelease Release)>();
        var seen=new HashSet<ReleaseVersion>();
        int unsupported=0;
        foreach(var row in doc.RootElement.EnumerateArray())
        {
            if(row.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid release entry.");
            if(Bool(row,"draft") is not bool draft||Bool(row,"prerelease") is not bool preview)
                throw new InvalidDataException("Missing release flags.");
            if(draft)continue;
            string? tag=Str(row,"tag_name");
            var version=Parse(tag);
            if(version is null){unsupported++;continue;}
            if(preview!=(version.Rank!=2))throw new InvalidDataException("Release channel and tag disagree.");
            if(channel=="stable"&&preview)continue;
            if(!seen.Add(version))throw new InvalidDataException("Ambiguous release version.");
            if(version.CompareTo(installed)<=0)continue;
            string normalized=tag!.StartsWith('v')?tag[1..]:tag;
            string name="LenovoBIOSManager-"+normalized+"-win-x64.zip";
            string releaseUrl="https://github.com/"+Repository+"/releases/tag/"+tag;
            string expectedUrl="https://github.com/"+Repository+"/releases/download/"+tag+"/"+name;
            string? assetName=null,assetUrl=null,hash=null;long? size=null;
            if(!row.TryGetProperty("assets",out var assets)||assets.ValueKind!=JsonValueKind.Array||assets.GetArrayLength()>100)
                throw new InvalidDataException("Invalid asset list.");
            foreach(var asset in assets.EnumerateArray())
            {
                if(asset.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid release asset.");
                if(Str(asset,"name")!=name)continue;
                if(assetName is not null)throw new InvalidDataException("Duplicate application ZIP asset.");
                if(Str(asset,"browser_download_url")!=expectedUrl||Str(asset,"state")!="uploaded"||
                    !asset.TryGetProperty("size",out var bytes)||!bytes.TryGetInt64(out long length)||length<=0||length>MaxAssetBytes)
                    throw new InvalidDataException("Application asset URL, state or size invalid.");
                assetName=name;assetUrl=expectedUrl;size=length;
                string? digest=Str(asset,"digest");
                if(digest is not null&&digest.Length!=0)
                {
                    if(!digest.StartsWith("sha256:",StringComparison.Ordinal)||!WimReadiness.IsSha256(digest[7..]))
                        throw new InvalidDataException("Invalid published asset digest.");
                    hash=digest[7..].ToUpperInvariant();
                }
            }
            candidates.Add((version,new(tag,normalized,preview,releaseUrl,assetName,assetUrl,size,hash)));
        }
        var latest=candidates.OrderByDescending(c=>c.Key).FirstOrDefault().Release;
        if(latest is not null)
            return new("UpdateAvailable",current,channel,
                latest.AssetName is null?"Newer release found, but no supported x64 ZIP is published.":latest.PublishedSha256 is null?
                "Newer release found. No published SHA-256; independent digest required before installation.":
                "Newer release found. Published SHA-256 is metadata, not independent trust.",latest);
        return new("NoNewerRelease",current,channel,
            "No newer supported release in the first 30 GitHub release entries. "+unsupported+" unsupported tag(s) ignored.");
    }

    public static async Task<ApplicationUpdateReport> CheckAsync(string current,string channel,CancellationToken token=default)
    {
        if(Parse(current) is null||channel is not ("stable" or "preview"))
            throw new ArgumentException("Supported installed version and channel required.");
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var client=MediaDownload.CreateClient();
            using var request=new HttpRequestMessage(HttpMethod.Get,Feed);
            request.Headers.UserAgent.ParseAdd("LenovoBIOSManager-UpdateCheck/1.0");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version","2022-11-28");
            request.Headers.AcceptEncoding.ParseAdd("identity");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri?.AbsoluteUri!=Feed||
                response.Content.Headers.ContentLength>MaxMetadata||
                response.Content.Headers.ContentEncoding.Any(e=>!e.Equals("identity",StringComparison.OrdinalIgnoreCase)))
                throw new HttpRequestException("GitHub response unavailable or unexpected (HTTP "+(int)response.StatusCode+").");
            using var stream=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var data=new MemoryStream();
            var buffer=new byte[32768];int n;
            while((n=await stream.ReadAsync(buffer,deadline.Token).ConfigureAwait(false))!=0)
            {
                if(data.Length+n>MaxMetadata)throw new InvalidDataException("Release metadata exceeds size limit.");
                data.Write(buffer,0,n);
            }
            return Review(current,channel,data.ToArray());
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch(Exception ex){return new("Unavailable",current,channel,ex.GetType().Name+": "+ex.Message);}
    }
}
