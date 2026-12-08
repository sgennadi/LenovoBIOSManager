using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareQueueWindow:Window
{
    private sealed record DisplayRow(string Target,string Wave,string Model,string Before,string Current,string Status,string Message);
    private readonly FleetFirmwareReviewReport? source;
    private readonly string mt,os;
    private readonly FirmwareCandidate? candidate;
    private FirmwareQueuePlan? plan;
    private FirmwareQueueReport? lastReport;
    private DateTimeOffset? checkedUtc;
    private string? savedDigest;
    private bool busy,updatingFilters;
    private CancellationTokenSource? operation;
    private DisplayRow[] allRows=[];
    private readonly StackPanel createFields=new();
    private readonly TextBox packageHash=new(){MaxLength=64,MinWidth=240},signerHash=new(){MaxLength=64,MinWidth=240},
        importHash=new(){MaxLength=64,MinWidth=240},digest=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap},
        search=new(){MinWidth=130};
    private readonly ComboBox pilot=new(){ItemsSource=Enumerable.Range(1,10).ToArray(),SelectedItem=1,Width=60},
        waveSize=new(){ItemsSource=Enumerable.Range(1,50).ToArray(),SelectedItem=10,Width=60},
        waveFilter=new(){MinWidth=100},stateFilter=new(){MinWidth=125};
    private readonly Button prepare=ButtonFor("Prepare plan"),load=ButtonFor("Open queue..."),save=ButtonFor("Save queue..."),
        copy=ButtonFor("Copy SHA-256"),check=ButtonFor("Check status"),cancel=ButtonFor("Cancel"),
        export=ButtonFor("Export results..."),close=ButtonFor("Close");
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)},
        details=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    private readonly ProgressBar progress=new(){Height=5};
    private readonly DataGrid table=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Single};

    public FirmwareQueueWindow(FleetFirmwareReviewReport? source=null,string mt="",string os="",FirmwareCandidate? candidate=null)
    {
        this.source=source;this.mt=mt;this.os=os;this.candidate=candidate;
        Title="Smart BIOS Update - Deployment Queue";Width=1050;Height=720;MinWidth=520;MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var h in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto,GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="Firmware Deployment Manager",FontSize=22,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Review-only pilot waves and post-restart observations. No firmware installation or reboot from this window.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)});
        var tabs=new TabControl{MaxHeight=205,Margin=new Thickness(0,0,0,4)};
        createFields.Children.Add(new TextBlock{Text=candidate is null?
            "Select a catalog package in Smart BIOS Update to prepare a new plan.":
            $"Selected cohort: {mt} | Windows {os} | {candidate.Id} | {candidate.Version}",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,4)});
        createFields.Children.Add(Field("Package SHA-256",packageHash));
        createFields.Children.Add(Field("Signer certificate SHA-256",signerHash));
        var sizes=new WrapPanel();
        sizes.Children.Add(Field("Pilot",pilot));sizes.Children.Add(Field("Wave size",waveSize));sizes.Children.Add(prepare);
        createFields.Children.Add(sizes);
        createFields.Children.Add(new TextBlock{Text="Default: one pilot, ten per later wave. Targets are alphabetical; review representativeness.",
            TextWrapping=TextWrapping.Wrap});
        tabs.Items.Add(new TabItem{Header="New plan",Content=new ScrollViewer{Content=createFields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
        var openFields=new StackPanel();
        openFields.Children.Add(new TextBlock{Text="Provide the independently reviewed SHA-256 of the existing queue file.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)});
        openFields.Children.Add(Field("Reviewed queue SHA-256",importHash));openFields.Children.Add(load);
        tabs.Items.Add(new TabItem{Header="Open existing",Content=openFields});
        if(source is null||candidate is null)tabs.SelectedIndex=1;
        top.Children.Add(tabs);top.Children.Add(summary);root.Children.Add(top);
        var filters=new WrapPanel{Margin=new Thickness(0,2,0,4)};
        filters.Children.Add(Field("Computer",search));filters.Children.Add(Field("Wave",waveFilter));
        filters.Children.Add(Field("Status",stateFilter));Grid.SetRow(filters,1);root.Children.Add(filters);
        Column("Computer","Target",2);Column("Wave","Wave",0.7);Column("Model","Model",1.1);
        Column("Original BIOS","Before",1.2);Column("Observed BIOS","Current",1.2);Column("Status","Status",1.6);
        Grid.SetRow(table,2);root.Children.Add(table);Grid.SetRow(details,3);root.Children.Add(details);
        var footer=new StackPanel();
        footer.Children.Add(status);footer.Children.Add(progress);footer.Children.Add(Field("Saved queue SHA-256",digest));
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,4,0,0)};
        foreach(var b in new[]{save,copy,check,cancel,export,close})actions.Children.Add(b);
        footer.Children.Add(actions);Grid.SetRow(footer,4);root.Children.Add(footer);Content=root;
        packageHash.TextChanged+=(_,_)=>Update();signerHash.TextChanged+=(_,_)=>Update();importHash.TextChanged+=(_,_)=>Update();
        prepare.Click+=(_,_)=>Prepare();load.Click+=async(_,_)=>await LoadAsync();save.Click+=async(_,_)=>await SaveAsync();
        copy.Click+=(_,_)=>{try{if(savedDigest is not null)Clipboard.SetText(savedDigest);}catch(Exception ex){status.Text=ex.Message;}};
        check.Click+=async(_,_)=>await CheckAsync();cancel.Click+=(_,_)=>{operation?.Cancel();status.Text="Cancelling queued reads; active CIM queries must return.";Update();};
        export.Click+=async(_,_)=>await ExportAsync();close.Click+=(_,_)=>Close();
        search.TextChanged+=(_,_)=>ApplyFilters();waveFilter.SelectionChanged+=(_,_)=>ApplyFilters();stateFilter.SelectionChanged+=(_,_)=>ApplyFilters();
        table.SelectionChanged+=(_,_)=>details.Text=table.SelectedItem is DisplayRow r?r.Target+": "+r.Message:"Select a computer to inspect its observation.";
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        status.Text="Prepare a plan or open a previously reviewed queue.";RefreshRows();Update();
    }

    private static Button ButtonFor(string value)=>new(){Content=value,Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,6,4)};
    private static FrameworkElement Field(string title,FrameworkElement control)
    {
        var row=new DockPanel{Margin=new Thickness(0,2,8,2),LastChildFill=true};
        var label=new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
        DockPanel.SetDock(label,Dock.Left);row.Children.Add(label);row.Children.Add(control);return row;
    }
    private void Column(string title,string property,double width)=>table.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    private void Update()
    {
        bool idle=!busy;
        prepare.IsEnabled=idle&&source is not null&&candidate is not null&&
            WimReadiness.IsSha256(packageHash.Text.Trim())&&WimReadiness.IsSha256(signerHash.Text.Trim());
        load.IsEnabled=idle&&WimReadiness.IsSha256(importHash.Text.Trim());
        packageHash.IsEnabled=signerHash.IsEnabled=importHash.IsEnabled=pilot.IsEnabled=waveSize.IsEnabled=idle;
        save.IsEnabled=idle&&plan is not null;copy.IsEnabled=idle&&savedDigest is not null;
        check.IsEnabled=idle&&plan is not null&&savedDigest is not null;
        export.IsEnabled=idle&&lastReport is not null&&savedDigest is not null;
        cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;close.IsEnabled=idle;progress.IsIndeterminate=busy;
    }
    private void SetPlan(FirmwareQueuePlan value,string? reviewedDigest)
    {
        plan=value;savedDigest=reviewedDigest;digest.Text=reviewedDigest??"";
        lastReport=null;checkedUtc=null;RefreshRows();Update();
    }
    private void RefreshRows()
    {
        var observed=lastReport?.Results.ToDictionary(r=>r.Target,StringComparer.OrdinalIgnoreCase);
        allRows=plan is null?[]:plan.Targets.Select(t=>{
            FirmwareQueueObservation? result=null;
            if(observed is not null)observed.TryGetValue(t.Target,out result);
            return new DisplayRow(t.Target,t.Wave.ToString(System.Globalization.CultureInfo.InvariantCulture),t.Model,
                t.Before.BiosVersion,result?.BiosVersion??"",result?.Status??"Planned",
                result?.Message??"Planned only; not checked.");
        }).Concat(plan.Excluded.Select(t=>new DisplayRow(t.Target,"Excluded","","","","Excluded",t.Reason))).ToArray();
        if(plan is null)summary.Text="No queue loaded.";
        else
        {
            int matched=lastReport?.Results.Count(r=>r.Status=="TargetVersionObserved")??0;
            summary.Text=$"{plan.MachineType} | Windows {plan.WindowsVersion} | {plan.Package.Candidate.Id} | {plan.Package.Candidate.Version} | "+
                $"{plan.Targets.Length} targets, {plan.Excluded.Length} excluded, {plan.Targets.Max(t=>t.Wave)} waves, {matched} target versions observed. "+
                (lastReport is null?"Not checked.":lastReport.Status+(lastReport.WaveForReview is int n?$" - wave {n} for review.":"."));
        }
        updatingFilters=true;
        waveFilter.ItemsSource=new[]{"All"}.Concat(allRows.Select(r=>r.Wave).Distinct()).ToArray();waveFilter.SelectedIndex=0;
        stateFilter.ItemsSource=new[]{"All"}.Concat(allRows.Select(r=>r.Status).Distinct().OrderBy(s=>s,StringComparer.Ordinal)).ToArray();stateFilter.SelectedIndex=0;
        updatingFilters=false;ApplyFilters();
    }
    private void ApplyFilters()
    {
        if(updatingFilters)return;
        string term=search.Text.Trim(),wave=waveFilter.SelectedItem as string??"All",state=stateFilter.SelectedItem as string??"All";
        table.ItemsSource=allRows.Where(r=>(wave=="All"||r.Wave==wave)&&(state=="All"||r.Status==state)&&
            (term.Length==0||r.Target.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    private void Prepare()
    {
        if(busy||source is null||candidate is null||pilot.SelectedItem is not int p||waveSize.SelectedItem is not int w)return;
        try
        {
            var prepared=FirmwareQueue.Create(source,mt,os,candidate.Id,packageHash.Text.Trim(),signerHash.Text.Trim(),p,w,DateTimeOffset.UtcNow);
            if(!FirmwareCachePolicy.SamePackage(candidate,prepared.Package.Candidate))throw new InvalidDataException("Selected package differs from the reviewed cohort.");
            SetPlan(prepared,null);status.Text="Plan prepared. Review all targets and exclusions, then save the queue. No installation authorized.";
        }
        catch(Exception ex){status.Text="Plan not prepared: "+ex.Message;}
    }
    private async Task LoadAsync()
    {
        if(busy)return;
        string expected=importHash.Text.Trim();
        var picker=new OpenFileDialog{Filter="Firmware queue (*.json)|*.json",CheckFileExists=true};
        if(!WimReadiness.IsSha256(expected)||picker.ShowDialog(this)!=true)return;
        busy=true;Update();
        try
        {
            var value=await Task.Run(()=>FirmwareQueue.Load(picker.FileName,expected,DateTimeOffset.UtcNow));
            SetPlan(value,expected.ToUpperInvariant());status.Text="Reviewed queue loaded; select Check status for fresh observations.";
        }
        catch(Exception ex){status.Text="Queue not loaded: "+ex.Message;}
        finally{busy=false;Update();}
    }
    private async Task SaveAsync()
    {
        if(busy||plan is null)return;
        var snapshot=plan;
        var picker=new SaveFileDialog{Filter="Firmware queue (*.json)|*.json",AddExtension=true,FileName="Firmware-Queue-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(picker.ShowDialog(this)!=true)return;
        busy=true;Update();
        try
        {
            string hash=await Task.Run(()=>FirmwareQueue.Export(picker.FileName,snapshot,DateTimeOffset.UtcNow));
            savedDigest=hash;digest.Text=hash;lastReport=null;checkedUtc=null;RefreshRows();
            status.Text="Queue saved. SHA-256 identifies the bytes, not approval. Review independently.";
        }
        catch(Exception ex){status.Text="Queue not saved: "+ex.Message;}
        finally{busy=false;Update();}
    }
    private async Task CheckAsync()
    {
        if(busy||plan is null||savedDigest is null)return;
        var snapshot=plan;
        using var cts=new CancellationTokenSource();
        operation=cts;busy=true;lastReport=null;checkedUtc=null;RefreshRows();Update();
        status.Text="Reading current firmware and Windows boot observations through Kerberos CIM...";
        try
        {
            lastReport=await FirmwareQueue.CheckAsync(snapshot,RemoteBiosInventory.ReadFirmwareDevice,DateTimeOffset.UtcNow,cts.Token);
            checkedUtc=DateTimeOffset.UtcNow;RefreshRows();status.Text=lastReport.Status+": observations only; no firmware action performed.";
        }
        catch(Exception ex){status.Text="Queue check unavailable: "+ex.Message;}
        finally{operation=null;busy=false;Update();}
    }
    private async Task ExportAsync()
    {
        if(busy||lastReport is null||savedDigest is null)return;
        var snapshot=lastReport;var hash=savedDigest;var time=checkedUtc;
        var picker=new SaveFileDialog{Filter="Queue observation report (*.json)|*.json",AddExtension=true,
            FileName="Firmware-Queue-Results-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(picker.ShowDialog(this)!=true)return;
        busy=true;Update();
        try
        {
            await Task.Run(()=>{
                using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,new{Schema=1,QueueSha256=hash,CheckedUtc=time,Report=snapshot},Codec.Json);output.Flush(true);
            });
            status.Text="Observation report exported with queue SHA-256.";
        }
        catch(Exception ex){status.Text="Results not exported: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
