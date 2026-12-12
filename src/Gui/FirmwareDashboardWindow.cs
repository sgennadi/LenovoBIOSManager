using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareDashboardView:DashboardPane
{
    private FirmwareDashboardSnapshot? snapshot;
    private FirmwareWaveJob? job;private string? jobHash;
    private CancellationTokenSource? operation;private bool busy;
    private readonly TextBox folder=new(){MinWidth=160},search=new(){MinWidth=130},
        pin=new(){MaxLength=64,MinWidth=220};
    private readonly ComboBox filter=new(){ItemsSource=new[]{"All","Observed","Waiting","Review","Error","Missing"},SelectedIndex=0,MinWidth=100};
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,6,0,6)},
        scope=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    private readonly Button browse=Btn("Browse..."),refresh=Btn("Refresh reports"),cancel=Btn("Cancel"),
        loadJob=Btn("Load job..."),clearJob=Btn("All jobs"),export=Btn("Export JSON..."),setup=Btn("Infrastructure setup..."),close=Btn("Close");
    private readonly DataGrid devices=GridFor(),history=GridFor(),issues=GridFor();
    private readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly ProgressBar progress=new(){Height=5};
    private readonly CheckBox autoRefresh=new(){Content="Auto refresh (60 s)",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,4)};
    private readonly DispatcherTimer refreshTimer=new(){Interval=TimeSpan.FromSeconds(60)};
    private readonly Button remember=Btn("Remember folder"),forget=Btn("Forget saved folder");
    internal FirmwareDashboardView(bool embedded=true)
    {
        UseLayoutRounding=true;FontSize=13;
        close.Visibility=embedded?Visibility.Collapsed:Visibility.Visible;
        var root=new Grid{Margin=new Thickness(embedded?6:14)};
        foreach(var h in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Firmware Dashboard",FontSize=24,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Central report folder | Imported observations, not authenticated compliance or flash approval.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)});
        var path=new DockPanel();DockPanel.SetDock(browse,Dock.Right);path.Children.Add(browse);path.Children.Add(folder);head.Children.Add(path);
        var prefs=new WrapPanel();prefs.Children.Add(remember);prefs.Children.Add(forget);head.Children.Add(prefs);
        var jobRow=new WrapPanel();jobRow.Children.Add(LabelFor("Reviewed job SHA-256",pin));jobRow.Children.Add(loadJob);jobRow.Children.Add(clearJob);
        var advanced=new Expander{Header="Job scope / expected computers",Content=jobRow,Margin=new Thickness(0,4,0,0)};
        head.Children.Add(advanced);head.Children.Add(scope);head.Children.Add(summary);root.Children.Add(head);
        var controls=new WrapPanel();controls.Children.Add(refresh);controls.Children.Add(cancel);controls.Children.Add(autoRefresh);
        controls.Children.Add(LabelFor("Computer",search));controls.Children.Add(LabelFor("Status",filter));Grid.SetRow(controls,1);root.Children.Add(controls);
        Col(devices,"Computer","Target",2);Col(devices,"Wave","Wave",.6);Col(devices,"Status","Status",1.8);
        Col(devices,"Observed BIOS","CurrentBios",1);Col(devices,"Target BIOS","TargetBios",1);
        Col(devices,"Collected","CapturedUtc",1.6);Col(devices,"History","HistoryCount",.6);Col(devices,"Stale","Stale",.6);
        Col(history,"Collected","Report.CapturedUtc",1.4);Col(history,"Status","Report.Status",1.5);
        Col(history,"BIOS","Report.Verification.CurrentBios",1);Col(history,"Vendor exit","Report.Verification.VendorExitCode",.7);
        Col(history,"Source","Source",1.4);
        Col(issues,"File","Source",1);Col(issues,"Reason","Reason",2);
        var tabs=new TabControl();
        var computerView=new Grid();computerView.RowDefinitions.Add(new RowDefinition{Height=new GridLength(2,GridUnitType.Star)});
        computerView.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        computerView.Children.Add(devices);Grid.SetRow(detail,1);computerView.Children.Add(detail);
        tabs.Items.Add(new TabItem{Header="Computers",Content=computerView});tabs.Items.Add(new TabItem{Header="History",Content=history});
        tabs.Items.Add(new TabItem{Header="Import diagnostics",Content=issues});Grid.SetRow(tabs,2);root.Children.Add(tabs);
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(progress);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};actions.Children.Add(setup);actions.Children.Add(export);actions.Children.Add(close);
        footer.Children.Add(actions);Grid.SetRow(footer,3);root.Children.Add(footer);Content=root;
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Choose central firmware JSON report folder"};if(WithPausedRefresh(()=>picker.ShowDialog(DialogOwner))==true)folder.Text=picker.FolderName;};
        folder.TextChanged+=(_,_)=>{autoRefresh.IsChecked=false;Invalidate();Update();};pin.TextChanged+=(_,_)=>Update();
        remember.Click+=(_,_)=>{status.Text=PreferenceStore.SaveFolder(folder.Text.Trim())?"Folder remembered; no automatic connection on next launch.":PreferenceStore.LastError??"Folder not saved.";};
        forget.Click+=(_,_)=>{status.Text=PreferenceStore.ForgetFolder()?"Saved folder forgotten.":PreferenceStore.LastError??"Folder not cleared.";};
        loadJob.Click+=async(_,_)=>await LoadJobAsync();clearJob.Click+=(_,_)=>{job=null;jobHash=null;pin.Clear();Invalidate();Update();};
        refresh.Click+=async(_,_)=>await RefreshAsync();
        autoRefresh.Checked+=(_,_)=>SyncTimer();
        autoRefresh.Unchecked+=(_,_)=>SyncTimer();
        refreshTimer.Tick+=async(_,_)=>{if(CanAutoRefresh)await RefreshAsync();};
        cancel.Click+=(_,_)=>{autoRefresh.IsChecked=false;operation?.Cancel();status.Text="Cancelling import...";Update();};
        export.Click+=async(_,_)=>await ExportAsync();
        setup.Click+=(_,_)=>{
            if(busy)return;
            WithPausedRefresh(()=>new FirmwareInfrastructureWindow(){Owner=DialogOwner}.ShowDialog());
        };
        close.Click+=(_,_)=>DialogOwner.Close();
        search.TextChanged+=(_,_)=>ApplyFilter();filter.SelectionChanged+=(_,_)=>ApplyFilter();
        devices.SelectionChanged+=(_,_)=>ShowDevice();history.SelectionChanged+=(_,_)=>{
            if(history.SelectedItem is FirmwareDashboardEvent e)status.Text=e.Report.Status+": "+e.Report.Message;
        };
        IsVisibleChanged+=(_,_)=>SyncTimer();
        IsEnabledChanged+=(_,_)=>SyncTimer();
        Loaded+=(_,_)=>SyncTimer();
        Unloaded+=(_,_)=>refreshTimer.Stop();
        SetId(folder,"FirmwareReportFolder");SetId(refresh,"ImportFirmwareReports");
        SetId(summary,"FirmwareReportSummary");SetId(autoRefresh,"FirmwareAutoRefresh");
        folder.Text=PreferenceStore.ReportFolder;
        Invalidate();Update();
        if(folder.Text.Length>0)status.Text="Remembered folder loaded. Select Refresh reports to connect.";
    }
    private bool modal;
    private bool CanAutoRefresh=>!modal&&!busy&&IsLoaded&&IsVisible&&IsEnabled&&autoRefresh.IsChecked==true&&
        !string.IsNullOrWhiteSpace(folder.Text);
    internal bool AutoRefreshRunning=>refreshTimer.IsEnabled;
    private void SyncTimer()
    {
        if(CanAutoRefresh){if(!refreshTimer.IsEnabled)refreshTimer.Start();}
        else refreshTimer.Stop();
    }
    private T WithPausedRefresh<T>(Func<T> action)
    {
        modal=true;SyncTimer();
        try{return action();}
        finally{modal=false;SyncTimer();}
    }
    internal override void Shutdown(){refreshTimer.Stop();base.Shutdown();}
    private static Button Btn(string value)=>new(){Content=value,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static DataGrid GridFor()=>new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Single};
    private static void Col(DataGrid grid,string title,string path,double width)=>grid.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(path),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    private static FrameworkElement LabelFor(string title,FrameworkElement item)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,8,4)};
        var label=new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
        DockPanel.SetDock(label,Dock.Left);row.Children.Add(label);row.Children.Add(item);return row;
    }
    private void Invalidate()
    {
        snapshot=null;summary.Text="No current report snapshot.";
        scope.Text=job is null?"All imported computers; missing reports require a pinned job roster.":
            $"Wave {job.Wave}: {job.Queue.Targets.Count(t=>t.Wave==job.Wave)} expected computers. Job {jobHash![..12]}...";
        issues.ItemsSource=null;status.Text="Choose a report folder and refresh.";ApplyFilter();
    }
    private void Update()
    {
        bool idle=!busy;
        browse.IsEnabled=folder.IsEnabled=pin.IsEnabled=clearJob.IsEnabled=close.IsEnabled=setup.IsEnabled=idle;
        loadJob.IsEnabled=idle&&WimReadiness.IsSha256(pin.Text.Trim());
        refresh.IsEnabled=idle&&!string.IsNullOrWhiteSpace(folder.Text);
        remember.IsEnabled=idle&&PreferenceStore.ValidateFolder(folder.Text.Trim()).Length>0;forget.IsEnabled=idle;
        autoRefresh.IsEnabled=idle&&!string.IsNullOrWhiteSpace(folder.Text);
        export.IsEnabled=idle&&snapshot is not null;cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;
        progress.IsIndeterminate=busy;
        SetActivity(busy);SyncTimer();
    }
    private void ApplyFilter()
    {
        string term=search.Text.Trim(),category=filter.SelectedItem as string??"All";
        string? selected=(devices.SelectedItem as FirmwareDashboardDevice)?.Target;
        devices.ItemsSource=snapshot?.Devices.Where(d=>(category=="All"||d.Category==category)&&
            (term.Length==0||d.Target.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(selected is not null&&devices.ItemsSource is FirmwareDashboardDevice[] rows)
            devices.SelectedItem=rows.FirstOrDefault(r=>r.Target==selected);
        ShowDevice();
    }
    private void ShowDevice()
    {
        if(devices.SelectedItem is FirmwareDashboardDevice d)
        {
            detail.Text=d.Target+" | "+d.Status+Environment.NewLine+d.Message+Environment.NewLine+FirmwareDashboard.Diagnostic(d.Status);
            history.ItemsSource=snapshot?.History.Where(e=>string.Equals(e.Report.Target,d.Target,StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        else
        {
            detail.Text="Select a computer for diagnostics. History shows all imported events when no computer is selected.";
            history.ItemsSource=snapshot?.History;
        }
    }
    private async Task LoadJobAsync()
    {
        if(busy||!WimReadiness.IsSha256(pin.Text.Trim()))return;
        string expected=pin.Text.Trim();
        var picker=new OpenFileDialog{Filter="Firmware job (*.json)|*.json",CheckFileExists=true};
        if(WithPausedRefresh(()=>picker.ShowDialog(DialogOwner))!=true)return;
        busy=true;Update();
        try{job=await Task.Run(()=>FirmwareWaveJobs.LoadForReporting(picker.FileName,expected,DateTimeOffset.UtcNow));
            jobHash=expected.ToUpperInvariant();Invalidate();status.Text="Pinned historical job loaded. Refresh reports.";}
        catch(Exception ex){status.Text="Job not loaded: "+ex.Message;}
        finally{busy=false;Update();}
    }
    private async Task RefreshAsync()
    {
        if(busy)return;
        string path=folder.Text.Trim();var selectedJob=job;var hash=jobHash;
        using var cts=new CancellationTokenSource();operation=cts;busy=true;Update();status.Text="Importing JSON reports...";
        try
        {
            snapshot=await Task.Run(()=>FirmwareDashboard.Import(path,DateTimeOffset.UtcNow,selectedJob,hash,cts.Token));
            summary.Text=$"Imported {snapshot.ImportedUtc.ToLocalTime():HH:mm:ss} | {snapshot.Devices.Length} computers | {snapshot.Observed} observed | {snapshot.Waiting} waiting | "+
                $"{snapshot.Review} review | {snapshot.Errors} errors | {snapshot.Missing} missing";
            issues.ItemsSource=snapshot.Issues;ApplyFilter();
            status.Text=$"{snapshot.History.Length} reports, {snapshot.Duplicates} duplicate files, {snapshot.Issues.Length} import issues."+
                (snapshot.Truncated?" File limit reached: results are incomplete.":"");
        }
        catch(OperationCanceledException){status.Text="Import cancelled; previous snapshot retained if available.";}
        catch(Exception ex){status.Text="Import unavailable; previous snapshot retained if available: "+ex.Message;}
        finally{operation=null;busy=false;Update();}
    }
    private async Task ExportAsync()
    {
        if(busy||snapshot is null)return;
        var data=snapshot;
        var picker=new SaveFileDialog{Filter="JSON dashboard (*.json)|*.json",AddExtension=true,FileName="Firmware-Dashboard-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(WithPausedRefresh(()=>picker.ShowDialog(DialogOwner))!=true)return;
        busy=true;Update();
        try
        {
            await Task.Run(()=>{using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,data,Codec.Json);output.Flush(true);});
            status.Text="Dashboard snapshot exported.";
        }
        catch(Exception ex){status.Text="Export failed: "+ex.Message;}
        finally{busy=false;Update();}
    }
}

// Retained compatibility host; the primary application embeds the same pane.
internal sealed class FirmwareDashboardWindow:DashboardPaneWindow
{
    public FirmwareDashboardWindow():base(new FirmwareDashboardView(false),"Firmware Dashboard",1120,760,640,500){}
}
