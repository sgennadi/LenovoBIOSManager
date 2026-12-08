namespace LenovoBiosManager.Core;

public sealed record FleetFirmwareDevice(string Target,string Status,string Message,string Model="",
    string MachineType="",string WindowsVersion="",string BiosVersion="",FirmwareBootObservation? Boot=null);
public sealed record FleetFirmwareCatalogGroup(string MachineType,string WindowsVersion,string[] Targets,
    FirmwareCatalogReport Catalog);
public sealed record FleetFirmwareRow(FleetFirmwareDevice Device,string Status,string Message,FirmwareCandidate[] Candidates);
public sealed record FleetFirmwareReviewReport(string Status,DateTimeOffset StartedUtc,DateTimeOffset FinishedUtc,
    FleetFirmwareCatalogGroup[] Groups,FleetFirmwareRow[] Results)
{
    public int ReviewCount=>Results.Count(r=>r.Status=="ReviewCandidates");
    public int SameImageCount=>Results.Count(r=>r.Status=="SameImageCode");
    public int NoCatalogCount=>Results.Count(r=>r.Status=="NoCatalogCandidates");
    public int NotApplicableCount=>Results.Count(r=>r.Status=="NotApplicable");
    public int IncompleteCount=>Results.Length-ReviewCount-SameImageCount-NoCatalogCount-NotApplicableCount;
    public int ExitCode=>Status=="Complete"?0:Status=="Cancelled"?130:3;
    public string Scope=>"Catalog review only; no install eligibility, download or firmware change.";
}

public static class FleetFirmwareReview
{
    public static string? WindowsClientVersion(string version,string productType,string build)
    {
        if(productType!="1"||!Version.TryParse(version,out var v)||v.Major!=10||v.Minor!=0||
            !int.TryParse(build,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int b)||
            b<10240||b>999999||v.Build!=b)return null;
        return b>=22000?"11":"10";
    }
    private static bool Known(string? value,int max)=>value is {Length:>0}&&value.Length<=max&&
        !string.IsNullOrWhiteSpace(value)&&!value.Any(char.IsControl)&&
        !value.Equals("Unknown",StringComparison.OrdinalIgnoreCase);
    private static bool Eligible(FleetFirmwareDevice d)=>d.Status=="Complete"&&
        Known(d.Model,256)&&Known(d.BiosVersion,512)&&
        d.MachineType is {Length:4}&&FirmwareCatalog.MachineType(d.Model)==d.MachineType&&
        d.WindowsVersion is ("10" or "11");
    private static bool Official(string? text,string extension)=>Uri.TryCreate(text,UriKind.Absolute,out var uri)&&
        FirmwareCatalog.OfficialFile(uri,extension);

    private static bool ValidCatalog(FirmwareCatalogReport? report,string mt,string os)
    {
        if(report is null||report.MachineType!=mt||report.WindowsVersion!=os||
            report.CatalogUrl!=FirmwareCatalog.CatalogUri(mt,os).AbsoluteUri||
            report.Candidates is null||report.Candidates.Length>32||report.Warnings is null||
            report.Status is not ("ReviewCandidates" or "NoCatalogCandidates" or "Partial" or "Unavailable"))
            return false;
        if(report.Status=="ReviewCandidates"&&(report.Candidates.Length==0||report.Warnings.Length!=0)||
            report.Status=="NoCatalogCandidates"&&(report.Candidates.Length!=0||report.Warnings.Length!=0))
            return false;
        return report.Candidates.All(c=>c is not null&&Known(c.Id,2048)&&Known(c.Version,512)&&
            Official(c.DescriptorUrl,".xml")&&Official(c.InstallerUrl,".exe"))&&
            report.Candidates.Select(c=>c.DescriptorUrl).Distinct(StringComparer.OrdinalIgnoreCase).Count()==report.Candidates.Length;
    }

    public static async Task<FleetFirmwareReviewReport> RunAsync(IEnumerable<string> values,
        Func<string,FleetFirmwareDevice> read,
        Func<string,string,CancellationToken,Task<FirmwareCatalogReport>> catalog,
        int parallelism=4,CancellationToken cancellation=default)
    {
        ArgumentNullException.ThrowIfNull(read);ArgumentNullException.ThrowIfNull(catalog);
        var targets=RemoteBatchInventory.Targets(values);
        if(parallelism is <1 or >8)throw new ArgumentOutOfRangeException(nameof(parallelism));
        var started=DateTimeOffset.UtcNow;
        var devices=new FleetFirmwareDevice?[targets.Length];
        int next=-1;
        void Worker()
        {
            while(!cancellation.IsCancellationRequested)
            {
                int index=Interlocked.Increment(ref next);
                if(index>=targets.Length||cancellation.IsCancellationRequested)return;
                string target=targets[index];
                try
                {
                    var device=read(target);
                    if(device is null||!target.Equals(device.Target,StringComparison.OrdinalIgnoreCase)||
                        device.Status is not ("Complete" or "NotLenovo" or "UnsupportedOS" or "Unavailable" or "IdentityMismatch")||
                        (device.Status=="Complete"&&!Eligible(device)))
                        throw new InvalidDataException("Invalid or mismatched device observation.");
                    devices[index]=device;
                }
                catch(Exception ex){devices[index]=new(target,"Unavailable","Inventory unavailable ("+ex.GetType().Name+").");}
            }
        }
        await Task.WhenAll(Enumerable.Range(0,Math.Min(targets.Length,parallelism))
            .Select(_=>Task.Run(Worker))).ConfigureAwait(false);
        var final=targets.Select((t,i)=>devices[i]??new FleetFirmwareDevice(t,"NotStarted","Cancelled before inventory.")).ToArray();
        var groups=final.Where(Eligible).GroupBy(d=>(d.MachineType,d.WindowsVersion))
            .OrderBy(g=>g.Key.MachineType,StringComparer.Ordinal).ThenBy(g=>g.Key.WindowsVersion,StringComparer.Ordinal).ToArray();
        var reports=new FleetFirmwareCatalogGroup?[groups.Length];
        int catalogNext=-1;
        async Task CatalogWorker()
        {
            while(!cancellation.IsCancellationRequested)
            {
                int index=Interlocked.Increment(ref catalogNext);
                if(index>=groups.Length||cancellation.IsCancellationRequested)return;
                var group=groups[index];
                string mt=group.Key.MachineType,os=group.Key.WindowsVersion;
                FirmwareCatalogReport? report=null;
                try
                {
                    report=await catalog(mt,os,cancellation).ConfigureAwait(false);
                    if(!ValidCatalog(report,mt,os))throw new InvalidDataException("Unexpected catalog response.");
                    // Group result contains no per-computer version inference.
                    report=report with{InstalledBios="Unknown",Candidates=report.Candidates.Select(c=>c with{Comparison="Review version"}).ToArray()};
                }
                catch(OperationCanceledException) when(cancellation.IsCancellationRequested){return;}
                catch(Exception ex){report=new("Unavailable",mt,os,"Unknown",FirmwareCatalog.CatalogUri(mt,os).AbsoluteUri,[],
                    ["Catalog unavailable ("+ex.GetType().Name+")."]);}
                reports[index]=new(mt,os,group.Select(d=>d.Target).ToArray(),report);
            }
        }
        // Avoid repeatedly contacting Lenovo for identical catalog keys.
        // Limit network requests to two independent catalog workers.
        await Task.WhenAll(Enumerable.Range(0,Math.Min(2,groups.Length)).Select(_=>CatalogWorker())).ConfigureAwait(false);
        var completed=reports.OfType<FleetFirmwareCatalogGroup>().ToArray();
        var byKey=completed.ToDictionary(g=>(g.MachineType,g.WindowsVersion));
        var rows=final.Select(d=>{
            if(d.Status is "NotLenovo" or "UnsupportedOS")return new FleetFirmwareRow(d,"NotApplicable",d.Message,[]);
            if(!Eligible(d))return new FleetFirmwareRow(d,d.Status=="NotStarted"?"NotStarted":"InventoryUnavailable",d.Message,[]);
            if(!byKey.TryGetValue((d.MachineType,d.WindowsVersion),out var group))
                return new FleetFirmwareRow(d,"NotStarted","Catalog query not completed.",[]);
            var report=group.Catalog;
            var candidates=report.Candidates.Select(c=>c with{Comparison=FirmwareCatalog.Compare(d.BiosVersion,c.Version)}).ToArray();
            if(report.Status=="NoCatalogCandidates")return new FleetFirmwareRow(d,"NoCatalogCandidates",
                "No BIOS package in this catalog; not proof that the firmware is current.",[]);
            if(report.Status!="ReviewCandidates")return new FleetFirmwareRow(d,"CatalogIncomplete","Catalog unavailable or incomplete; no update conclusion.",candidates);
            if(candidates.Length>0&&candidates.All(c=>c.Comparison=="Same image code"))
                return new FleetFirmwareRow(d,"SameImageCode","All listed image codes match; not proof of full firmware compliance.",candidates);
            return new FleetFirmwareRow(d,"ReviewCandidates","Review the exact model, vendor documentation, source/target BIOS and signed package.",candidates);
        }).ToArray();
        string status=rows.Any(r=>r.Status=="NotStarted")?"Cancelled":
            rows.Any(r=>r.Status is "InventoryUnavailable" or "CatalogIncomplete")?"Partial":"Complete";
        return new(status,started,DateTimeOffset.UtcNow,completed,rows);
    }
}
