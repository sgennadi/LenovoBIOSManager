using System.Net;

namespace LenovoBiosManager.Core;

// GitHub release assets require an HTTPS redirect to a signed CDN URL.
// Keep this narrow policy separate from direct-only Lenovo/media downloads.
public static class ApplicationAssetDownload
{
    public static DownloadSource Source(ApplicationRelease release,string current,string approvedHash)
    {
        if(!ApplicationUpdates.IsNewer(release.Version,current)||
            release.Tag!=release.Version&&release.Tag!="v"+release.Version||
            release.Preview!=release.Version.Contains('-')||
            !WimReadiness.IsSha256(approvedHash))
            throw new InvalidDataException("Newer supported release and independently approved SHA-256 required.");
        string name="LenovoBIOSManager-"+release.Version+"-win-x64.zip";
        string origin="https://github.com/"+ApplicationUpdates.Repository+"/releases/";
        string url=origin+"download/"+release.Tag+"/"+name;
        if(release.AssetName!=name||release.AssetUrl!=url||release.ReleaseUrl!=origin+"tag/"+release.Tag||
            release.AssetBytes is not long size||size<=0||size>ApplicationUpdates.MaxAssetBytes||
            release.PublishedSha256 is not null&&(!WimReadiness.IsSha256(release.PublishedSha256)||
                !approvedHash.Equals(release.PublishedSha256,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Release asset identity, size or published SHA-256 conflicts with the approved ZIP.");
        return MediaDownload.Source(url,approvedHash,"Application ZIP",size,false);
    }

    public static bool AllowedRedirect(Uri uri)=>
        uri.IsAbsoluteUri&&uri.Scheme==Uri.UriSchemeHttps&&uri.IsDefaultPort&&
        uri.UserInfo.Length==0&&uri.Fragment.Length==0&&uri.AbsoluteUri.Length<=16384&&
        (uri.IdnHost.Equals("release-assets.githubusercontent.com",StringComparison.OrdinalIgnoreCase)||
            uri.IdnHost.Equals("objects.githubusercontent.com",StringComparison.OrdinalIgnoreCase))&&
        (uri.AbsolutePath.StartsWith("/github-production-release-asset/",StringComparison.Ordinal)||
            uri.AbsolutePath.StartsWith("/github-production-release-asset-",StringComparison.Ordinal));

    // Injected client permits protocol tests without a real GitHub download.
    public static async Task<VerifiedDownload> CopyAsync(HttpClient client,ApplicationRelease release,string current,string approvedHash,
        Stream output,Action<long>? reserve,IProgress<TransferProgress>? progress,CancellationToken token=default)
    {
        var source=Source(release,current,approvedHash);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        var ct=deadline.Token;
        Uri next=source.Uri;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        for(int redirects=0;redirects<=2;redirects++)
        {
            ct.ThrowIfCancellationRequested();
            if(!seen.Add(next.AbsoluteUri))throw new InvalidDataException("Release asset redirect loop.");
            using var request=new HttpRequestMessage(HttpMethod.Get,next);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            request.Headers.UserAgent.ParseAdd("LenovoBIOSManager-UpdateDownload/1.0");
            using var headers=CancellationTokenSource.CreateLinkedTokenSource(ct);
            headers.CancelAfter(TimeSpan.FromSeconds(45));
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,headers.Token).ConfigureAwait(false);
            if(response.RequestMessage?.RequestUri is not Uri received||received.AbsoluteUri!=next.AbsoluteUri)
                throw new InvalidDataException("Unexpected automatic release asset redirect.");
            if(response.StatusCode==HttpStatusCode.OK)
            {
                if(response.Content.Headers.ContentLength!=source.MaxBytes)
                    throw new InvalidDataException("Downloaded asset size differs from reviewed release metadata.");
                return await MediaDownload.CopyResponseAsync(response,source,output,reserve,progress,ct).ConfigureAwait(false);
            }
            if(response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)||
                redirects==2||response.Headers.Location is not Uri target||!AllowedRedirect(target))
                throw new InvalidDataException("Unexpected release asset redirect or HTTP status "+(int)response.StatusCode+".");
            next=target;
        }
        throw new InvalidDataException("Too many release asset redirects.");
    }
}
