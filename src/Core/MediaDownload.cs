using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace LenovoBiosManager.Core;

public sealed record DownloadSource(Uri Uri,string Sha256,string Label,long MaxBytes);
public sealed record TransferProgress(string Stage,long Bytes,long TotalBytes)
{
    public double Percent=>TotalBytes>0?Math.Clamp(Bytes*100.0/TotalBytes,0,100):0;
}
public sealed record VerifiedDownload(long Bytes,string Sha256);

public static class MediaDownload
{
    public const long MaxWim=8L*1024*1024*1024;
    public const long MaxSdi=128L*1024*1024;
    public static DownloadSource Source(string url,string hash,string label,long limit,bool allowHttp)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||
            string.IsNullOrWhiteSpace(uri.Host)||uri.UserInfo.Length!=0||uri.Fragment.Length!=0||uri.Query.Length!=0)
            throw new ArgumentException("Use a direct HTTP/HTTPS file URL without credentials, query or fragment.");
        if(uri.Scheme=="http"&&!allowHttp)throw new ArgumentException("Plain HTTP requires explicit opt-in.");
        if(!WimReadiness.IsSha256(hash))throw new ArgumentException("An independently trusted SHA-256 is required.");
        if(limit<=0||limit>MaxWim)throw new ArgumentOutOfRangeException(nameof(limit));
        return new(uri,hash.ToUpperInvariant(),label,limit);
    }
    public static HttpClient CreateClient()=>new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,Credentials=null,
        AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(20),
        MaxResponseHeadersLength=32
    }){Timeout=Timeout.InfiniteTimeSpan};
    public static async Task<VerifiedDownload> CopyAsync(HttpClient client,DownloadSource source,
        Stream output,Action<long>? reserveCheck,IProgress<TransferProgress>? progress,CancellationToken token)
    {
        if(!WimReadiness.IsSha256(source.Sha256)||source.MaxBytes<=0||source.MaxBytes>MaxWim)
            throw new InvalidDataException("Invalid download policy.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromHours(2));
        var ct=deadline.Token;
        using var request=new HttpRequestMessage(HttpMethod.Get,source.Uri);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        using var headers=CancellationTokenSource.CreateLinkedTokenSource(ct);
        headers.CancelAfter(TimeSpan.FromSeconds(45));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,headers.Token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK)
            throw new HttpRequestException($"Unexpected HTTP status {(int)response.StatusCode}; direct HTTP 200 required.");
        if(response.RequestMessage?.RequestUri is Uri finalUri&&!finalUri.Equals(source.Uri))
            throw new InvalidDataException("Redirects are not permitted.");
        return await CopyResponseAsync(response,source,output,reserveCheck,progress,ct).ConfigureAwait(false);
    }
    // Shared bounded streaming verification. The caller must establish the
    // transport policy and validate HTTP status and response URI first.
    internal static async Task<VerifiedDownload> CopyResponseAsync(HttpResponseMessage response,DownloadSource source,
        Stream output,Action<long>? reserveCheck,IProgress<TransferProgress>? progress,CancellationToken ct)
    {
        if(!WimReadiness.IsSha256(source.Sha256)||source.MaxBytes<=0||source.MaxBytes>MaxWim)
            throw new InvalidDataException("Invalid download policy.");
        if(response.Content.Headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Encoded content not supported.");
        if(response.Content.Headers.ContentLength is not long length||length<=0||length>source.MaxBytes)
            throw new InvalidDataException("Missing or invalid Content-Length, or size exceeds limit.");
        reserveCheck?.Invoke(length);
        using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];
        long copied=0;
        var timer=Stopwatch.StartNew();
        progress?.Report(new(source.Label,0,length));
        while(copied<length)
        {
            int count;
            using(var idle=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-copied)),idle.Token).ConfigureAwait(false);
            }
            if(count==0)throw new EndOfStreamException("Truncated response.");
            hash.AppendData(buffer,0,count);
            await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
            copied+=count;
            if(timer.ElapsedMilliseconds>=250||copied==length)
            {progress?.Report(new(source.Label,copied,length));timer.Restart();}
        }
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            if(await input.ReadAsync(buffer.AsMemory(0,1),idle.Token).ConfigureAwait(false)!=0)
                throw new InvalidDataException("Unexpected bytes after advertised length.");
        }
        string digest=Convert.ToHexString(hash.GetHashAndReset());
        if(!digest.Equals(source.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{source.Label} SHA-256 mismatch.");
        await output.FlushAsync(ct).ConfigureAwait(false);
        return new(copied,digest);
    }
}
