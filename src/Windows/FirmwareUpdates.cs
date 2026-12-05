using System.Management;
using System.Net;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Windows;

public static class FirmwareUpdates
{
    public static async Task<FirmwareCatalogReport> CheckLocalAsync(CancellationToken token=default)
    {
        string mt="",os="",bios="";
        try
        {
            var inventory=new WmiProvider().Scan();
            bios=inventory.BiosVersion;
            if(!inventory.IsLenovo)throw new InvalidDataException("Lenovo hardware not identified.");
            mt=FirmwareCatalog.MachineType(ReadOne("SELECT Name FROM Win32_ComputerSystemProduct","Name"))??"";
            if(mt.Length!=4||FirmwareCatalog.MachineType(inventory.Model)!=mt)
                throw new InvalidDataException("Machine type missing or disagrees with system model.");
            if(ReadOne("SELECT ProductType FROM Win32_OperatingSystem","ProductType")!="1"||
                !int.TryParse(ReadOne("SELECT BuildNumber FROM Win32_OperatingSystem","BuildNumber"),out int build)||
                build<10240||Environment.OSVersion.Version.Major!=10)
                throw new InvalidDataException("Windows 10/11 client catalog required.");
            os=build>=22000?"11":"10";
            return await CheckAsync(mt,os,bios,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){return new("Unavailable",mt,os,bios,"",[],[$"{ex.GetType().Name}: {ex.Message}"]);}
    }
    public static async Task<FirmwareCatalogReport> CheckAsync(string mt,string windows,string installed="Unknown",CancellationToken token=default)
    {
        var origin=FirmwareCatalog.CatalogUri(mt,windows);
        var candidates=new List<FirmwareCandidate>();var warnings=new List<string>();
        using var client=MediaDownload.CreateClient();
        try
        {
            using var catalog=await Fetch(client,origin,8*1024*1024,token).ConfigureAwait(false);
            foreach(var uri in FirmwareCatalog.ReadCatalog(catalog,origin))
            {
                try
                {
                    using var desc=await Fetch(client,uri,1024*1024,token).ConfigureAwait(false);
                    candidates.Add(FirmwareCatalog.ReadDescriptor(desc,uri,installed));
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
                catch(Exception ex){warnings.Add($"{uri}: {ex.Message}");}
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch(Exception ex){warnings.Add(ex.Message);}
        return new(warnings.Count>0?(candidates.Count>0?"Partial":"Unavailable"):
            candidates.Count==0?"NoCatalogCandidates":"ReviewCandidates",mt.ToUpperInvariant(),windows,installed,
            origin.AbsoluteUri,candidates.ToArray(),warnings.ToArray());
    }
    private static string ReadOne(string query,string property)
    {
        using var search=new ManagementObjectSearcher(@"root\cimv2",query);
        search.Options.Timeout=TimeSpan.FromSeconds(20);
        using var rows=search.Get();
        if(rows.Count!=1)throw new InvalidDataException("Ambiguous hardware or OS inventory.");
        foreach(ManagementObject row in rows)
            using(row)return Convert.ToString(row[property],System.Globalization.CultureInfo.InvariantCulture)??"";
        throw new InvalidDataException("Inventory unavailable.");
    }
    private static async Task<MemoryStream> Fetch(HttpClient client,Uri uri,int limit,CancellationToken token)
    {
        if(!FirmwareCatalog.OfficialFile(uri,".xml"))throw new InvalidDataException("Non-official XML URL.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri!=uri||
            response.Content.Headers.ContentLength>limit||response.Content.Headers.ContentEncoding.Any(e=>e!="identity"))
            throw new IOException("Unexpected catalog response.");
        using var input=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var data=new MemoryStream();
        try
        {
            byte[] buffer=new byte[32768];int n;
            while((n=await input.ReadAsync(buffer,timeout.Token).ConfigureAwait(false))!=0)
            {
                if(data.Length+n>limit)throw new InvalidDataException("XML exceeds size limit.");
                data.Write(buffer,0,n);
            }
            if(data.Length==0)throw new InvalidDataException("Empty XML.");
            data.Position=0;return data;
        }
        catch{data.Dispose();throw;}
    }
}
