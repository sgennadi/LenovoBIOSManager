using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class EnterpriseInventoryWindow:Window
{
    private readonly DirectoryInventoryReport roster;
    private readonly string prefix,ownerKey;
    private readonly string[] targets;
    private readonly EnterpriseInventoryStore store;
    private readonly Func<Guid,int,IProgress<EnterpriseInventoryProgress>?,CancellationToken,Task<EnterpriseInventoryProgress>> runJob;
    private readonly Func<Guid,CancellationToken,Task<EnterpriseInventoryJob>> retryJob;
    private readonly ComboBox jobs=new(){MinWidth=240,DisplayMemberPath="CreatedUtc"};
    private readonly ComboBox degree=new(){Width=60,ItemsSource=new[]{1,2,4,8},SelectedItem=4};
    private readonly ComboBox filter=new(){MinWidth=125,ItemsSource=Enum.GetValues<EnterpriseInventoryFilter>(),SelectedItem=EnterpriseInventoryFilter.All};
    private EnterpriseInventoryFilter ActiveFilter=>filter.SelectedItem is EnterpriseInventoryFilter value?value:EnterpriseInventoryFilter.All;
    private readonly DataGrid results=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true};
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
    private readonly ProgressBar progress=new(){Height=8,Minimum=0,Maximum=1,Margin=new Thickness(0,6,0,0)};
    private readonly Button create=ButtonFor("New job"),start=ButtonFor("Start / Resume"),
        pause=ButtonFor("Pause"),retry=ButtonFor("Retry unavailable"),history=ButtonFor("BIOS history"),previous=ButtonFor("Previous"),next=ButtonFor("Next"),close=ButtonFor("Close");
    private CancellationTokenSource? operation;
    private readonly Button dashboard=ButtonFor("Fleet dashboard");
    private EnterpriseFirmwareDashboardWindow? dashboardWindow;
    private EnterpriseBiosHistoryWindow? historyWindow;
    private bool loading;
    private const int PageSize=100;
    private int offset;
    private EnterpriseInventoryJob? selected;

    internal EnterpriseInventoryWindow(DirectoryInventoryReport roster,string prefix,string[] targets,
        EnterpriseInventoryStore? fixtureStore=null,string? fixtureOwner=null,
        Func<Guid,int,IProgress<EnterpriseInventoryProgress>?,CancellationToken,Task<EnterpriseInventoryProgress>>? fixtureRun=null,
        Func<Guid,CancellationToken,Task<EnterpriseInventoryJob>>? fixtureRetry=null)
    {
        this.roster=roster;this.prefix=prefix;this.targets=targets.ToArray();
        EnterpriseInventoryStore.AuthorizedTargets(roster);
        ownerKey=fixtureOwner??RemoteBiosInventory.EnterpriseOwnerKey();
        store=fixtureStore??RemoteBiosInventory.OpenEnterpriseStore();
        runJob=fixtureRun??((id,parallel,updates,token)=>RemoteBiosInventory.RunEnterpriseAsync(store,id,roster.Controller??"auto",parallel,updates,token));
        retryJob=fixtureRetry??((id,token)=>RemoteBiosInventory.RetryEnterpriseAsync(store,id,roster.Controller??"auto",token));
        Title="Fleet inventory jobs | "+UiBrand.Version;Icon=UiBrand.Icon;Width=1040;Height=700;MinWidth=600;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="Fleet inventory jobs",FontSize=22,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text=$"{roster.Domain} | {targets.Length:N0} eligible filtered computers (all pages)",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)});
        header.Children.Add(new TextBlock{Text=roster.BaseDn+" | Read-only. Each completed block is saved; no passwords or BIOS settings are written.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)});
        var controls=new WrapPanel();
        foreach(var item in new Control[]{jobs,create,start,pause})controls.Children.Add(item);
        controls.Children.Add(new TextBlock{Text="Workers",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,4,0)});
        controls.Children.Add(degree);header.Children.Add(controls);
        header.Children.Add(summary);header.Children.Add(progress);
        var filters=new WrapPanel{Margin=new Thickness(0,6,0,4)};
        filters.Children.Add(new TextBlock{Text="Results",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)});
        filters.Children.Add(filter);filters.Children.Add(retry);filters.Children.Add(history);filters.Children.Add(dashboard);header.Children.Add(filters);root.Children.Add(header);
        Column("Computer","Target",2);Column("Status","Status",1.3);Column("Manufacturer","Manufacturer",1.2);
        Column("Model","Model",1.4);Column("BIOS","Bios",1.1);Column("Settings","Settings",.7);
        Column("HRESULT","HResult",1);Column("Checked UTC","CheckedUtc",1.7);
        Grid.SetRow(results,1);root.Children.Add(results);
        var footer=new StackPanel();
        footer.Children.Add(status);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,5,0,0)};
        buttons.Children.Add(previous);buttons.Children.Add(next);buttons.Children.Add(close);footer.Children.Add(buttons);
        Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;
        foreach(var (element,id) in new (DependencyObject,string)[]{
            (jobs,"EnterpriseJobs"),(create,"EnterpriseCreate"),(start,"EnterpriseStart"),(pause,"EnterprisePause"),
            (results,"EnterpriseResults"),(progress,"EnterpriseProgress"),(status,"EnterpriseStatus"),
            (previous,"EnterprisePrevious"),(next,"EnterpriseNext"),(filter,"EnterpriseFilter"),(retry,"EnterpriseRetry"),(history,"EnterpriseHistory"),(dashboard,"EnterpriseDashboard")})
            System.Windows.Automation.AutomationProperties.SetAutomationId(element,id);
        jobs.SelectionChanged+=(_,_)=>{if(loading)return;offset=0;selected=jobs.SelectedItem as EnterpriseInventoryJob;RefreshRows();};
        filter.SelectionChanged+=(_,_)=>{offset=0;RefreshRows();};
        create.Click+=async(_,_)=>await CreateAsync();
        start.Click+=async(_,_)=>await RunAsync();
        retry.Click+=async(_,_)=>await RetryAsync();
        dashboard.ToolTip="Summarize all saved results for this job, independent of the results filter.";
        dashboard.Click+=(_,_)=>ShowDashboard();
        history.Click+=(_,_)=>ShowHistory();
        results.SelectionChanged+=(_,_)=>UpdateHistoryButton();
        history.ToolTip="View previous saved observations for the selected AD identity.";
        results.SelectionMode=DataGridSelectionMode.Single;
        pause.Click+=(_,_)=>{operation?.Cancel();pause.IsEnabled=false;status.Text="Pausing after active WMI requests return; checkpoints will be saved.";};
        previous.Click+=(_,_)=>{offset=Math.Max(0,offset-PageSize);RefreshRows();};
        next.Click+=(_,_)=>{offset+=PageSize;RefreshRows();};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(operation is not null){e.Cancel=true;status.Text="Pause and allow active requests to finish before closing."; }};
        ReloadJobs(null);
        status.Text="Create a job from all eligible filtered computers, or select a saved job for this AD scope.";
    }
    private static Button ButtonFor(string label)=>new(){Content=label,MinHeight=28,Padding=new Thickness(10,4,10,4),Margin=new Thickness(5,0,0,4)};
    private void Column(string title,string property,double weight)=>results.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
    private void ReloadJobs(Guid? id)
    {
        loading=true;
        try
        {
            var list=store.List(ownerKey,roster.Domain!,roster.BaseDn!,prefix);
            jobs.ItemsSource=list;
            selected=id is Guid key?list.FirstOrDefault(j=>j.Id==key):list.FirstOrDefault();
            jobs.SelectedItem=selected;
        }
        finally{loading=false;}
        offset=0;RefreshRows();
    }
    private void RefreshRows()
    {
        if(selected is not null)
        {
            selected=store.Get(selected.Id);
            int count=selected.Count(ActiveFilter);
            offset=Math.Clamp(offset,0,Math.Max(0,(count-1)/PageSize*PageSize));
            results.ItemsSource=count==0?Array.Empty<EnterpriseInventoryRow>():store.Rows(selected.Id,offset,PageSize,ActiveFilter);
            string page=count==0?"0 matching":$"{offset+1:N0}–{Math.Min(offset+PageSize,count):N0} of {count:N0} matching";
            progress.Maximum=Math.Max(1,selected.Total);progress.Value=selected.Processed;
            summary.Text=$"{selected.Processed:N0}/{selected.Total:N0} processed | {selected.Complete:N0} complete | {selected.NotLenovo:N0} non-Lenovo | {selected.Other:N0} review/skip | {selected.Pending:N0} pending | {page}";
        }
        else{results.ItemsSource=null;summary.Text="No jobs for this operator and scope.";progress.Maximum=1;progress.Value=0;}
        Update();
    }
    private void Update()
    {
        bool idle=operation is null;
        jobs.IsEnabled=degree.IsEnabled=filter.IsEnabled=idle;
        create.IsEnabled=idle&&targets.Length>0;
        start.IsEnabled=idle&&selected?.Pending>0;
        retry.IsEnabled=false;
        if(idle&&selected is {Pending:0,Other:>0})
        {
            try{retry.IsEnabled=store.HasRetryCandidates(selected.Id,ownerKey);}
            catch(Exception ex){status.Text="Cannot inspect retry eligibility: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        }
        pause.IsEnabled=!idle&&operation?.IsCancellationRequested==false;
        previous.IsEnabled=idle&&offset>0;next.IsEnabled=idle&&selected is not null&&offset+PageSize<selected.Count(ActiveFilter);
        close.IsEnabled=idle;
        dashboard.IsEnabled=selected is not null;
        UpdateHistoryButton();
    }
    private void UpdateHistoryButton()=>history.IsEnabled=operation is null&&selected is not null&&
        results.SelectedItem is EnterpriseInventoryRow {ObjectGuid:Guid guid}&&guid!=Guid.Empty;
    private void ShowDashboard()
    {
        if(selected is null)return;
        try
        {
            dashboardWindow?.Close();
            var window=new EnterpriseFirmwareDashboardWindow(store,selected.Id,ownerKey){Owner=this};
            dashboardWindow=window;
            window.Closed+=(_,_)=>{if(ReferenceEquals(dashboardWindow,window))dashboardWindow=null;};
            window.Show();
        }
        catch(Exception ex){status.Text="Cannot open dashboard. "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
    }
    private void ShowHistory()
    {
        if(!history.IsEnabled||selected is null||results.SelectedItem is not EnterpriseInventoryRow row)return;
        try
        {
            historyWindow?.Close();
            var window=new EnterpriseBiosHistoryWindow(store,selected.Id,row.Target,ownerKey){Owner=this};
            historyWindow=window;
            window.Closed+=(_,_)=>{if(ReferenceEquals(historyWindow,window))historyWindow=null;};
            window.Show();
        }
        catch(Exception ex){status.Text="Cannot open history: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
    }
    private async Task CreateAsync()
    {
        if(operation is not null||targets.Length==0)return;
        using var token=new CancellationTokenSource();
        operation=token;Update();pause.IsEnabled=false;
        try
        {
            var job=await Task.Run(()=>store.Create(roster,prefix,ownerKey,targets));
            ReloadJobs(job.Id);
            status.Text="Job saved. Select Start / Resume to revalidate AD and begin read-only inventory.";
        }
        catch(Exception ex){status.Text="Job not created: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{operation=null;Update();}
    }
    private async Task RetryAsync()
    {
        if(operation is not null||!retry.IsEnabled||selected is not {Pending:0,Other:>0})return;
        Guid sourceId=selected.Id;
        using var token=new CancellationTokenSource();
        operation=token;Update();pause.IsEnabled=false;
        status.Text="Revalidating AD before creating retry job...";
        try
        {
            var job=await Task.Run(()=>retryJob(sourceId,token.Token));
            filter.SelectedItem=EnterpriseInventoryFilter.All;
            ReloadJobs(job.Id);
            status.Text=$"Retry job saved: {job.Total:N0} eligible targets. Original results retained. Select Start / Resume.";
        }
        catch(Exception ex){status.Text="Retry job not created: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{operation=null;Update();}
    }
    private async Task RunAsync()
    {
        if(operation is not null||selected is null||selected.Pending==0||degree.SelectedItem is not int parallel)return;
        Guid id=selected.Id;
        using var token=new CancellationTokenSource();
        operation=token;Update();
        status.Text="Revalidating the authenticated AD scope before starting pending reads...";
        var updates=new Progress<EnterpriseInventoryProgress>(value=>{
            if(!ReferenceEquals(operation,token)||value.Job.Id!=id)return;
            selected=value.Job;
            RefreshRows();status.Text=token.IsCancellationRequested?"Pausing; checkpoint saved.":value.Reason;
        });
        try
        {
            var outcome=await Task.Run(()=>runJob(id,parallel,updates,token.Token));
            selected=outcome.Job;RefreshRows();status.Text=outcome.Reason;
        }
        catch(OperationCanceledException){status.Text="Paused before new reads; saved results retained.";}
        catch(Exception ex){status.Text="Job stopped: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{operation=null;Update();}
    }
}
