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
    private readonly Func<Guid,int,EnterpriseInventoryFilter,EnterpriseInventoryPage> readPage;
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
    private bool loading=true,reading,refreshAgain,closed,initialized,canPause,pageValid,retryEligible;
    private Task? pageLoad;
    private const int PageSize=100;
    private int offset;
    private EnterpriseInventoryJob? selected;

    internal EnterpriseInventoryWindow(DirectoryInventoryReport roster,string prefix,string[] targets,
        EnterpriseInventoryStore? fixtureStore=null,string? fixtureOwner=null,
        Func<Guid,int,IProgress<EnterpriseInventoryProgress>?,CancellationToken,Task<EnterpriseInventoryProgress>>? fixtureRun=null,
        Func<Guid,CancellationToken,Task<EnterpriseInventoryJob>>? fixtureRetry=null,
        Func<Guid,int,EnterpriseInventoryFilter,EnterpriseInventoryPage>? fixturePage=null)
    {
        this.roster=roster;this.prefix=prefix;this.targets=targets.ToArray();
        EnterpriseInventoryStore.AuthorizedTargets(roster);
        ownerKey=fixtureOwner??RemoteBiosInventory.EnterpriseOwnerKey();
        store=fixtureStore??RemoteBiosInventory.OpenEnterpriseStore();
        runJob=fixtureRun??((id,parallel,updates,token)=>RemoteBiosInventory.RunEnterpriseAsync(store,id,roster.Controller??"auto",parallel,updates,token));
        retryJob=fixtureRetry??((id,token)=>RemoteBiosInventory.RetryEnterpriseAsync(store,id,roster.Controller??"auto",token));
        readPage=fixturePage??((id,offset,active)=>store.ReadPage(id,ownerKey,roster.Domain!,roster.BaseDn!,prefix,offset,PageSize,active));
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
        jobs.SelectionChanged+=async(_,_)=>{if(loading)return;offset=0;selected=jobs.SelectedItem as EnterpriseInventoryJob;pageValid=false;await RequestRows();};
        filter.SelectionChanged+=async(_,_)=>{if(loading)return;offset=0;pageValid=false;await RequestRows();};
        create.Click+=async(_,_)=>await CreateAsync();
        start.Click+=async(_,_)=>await RunAsync();
        retry.Click+=async(_,_)=>await RetryAsync();
        dashboard.ToolTip="Summarize all saved results for this job, independent of the results filter.";
        dashboard.Click+=(_,_)=>ShowDashboard();
        history.Click+=(_,_)=>ShowHistory();
        results.SelectionChanged+=(_,_)=>UpdateHistoryButton();
        history.ToolTip="View previous saved observations for the selected AD identity.";
        results.SelectionMode=DataGridSelectionMode.Single;
        pause.Click+=(_,_)=>{if(!pause.IsEnabled)return;operation?.Cancel();pause.IsEnabled=false;status.Text="Pausing after active WMI requests return; checkpoints will be saved.";};
        previous.Click+=async(_,_)=>{if(!previous.IsEnabled)return;offset=Math.Max(0,offset-PageSize);pageValid=false;await RequestRows();};
        next.Click+=async(_,_)=>{if(!next.IsEnabled)return;offset+=PageSize;pageValid=false;await RequestRows();};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(operation is not null){e.Cancel=true;status.Text="Pause and allow active requests to finish before closing."; }};
        Closed+=(_,_)=>closed=true;
        status.Text="Reading saved jobs…";
        Update();
        Loaded+=async(_,_)=>{
            if(initialized)return;
            initialized=true;
            try
            {
                await ReloadJobsAsync(null);
                if(!closed&&pageValid)status.Text="Create a job from all eligible filtered computers, or select a saved job for this AD scope.";
            }
            catch(Exception ex){if(!closed)status.Text="Cannot load saved jobs: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        };
    }
    private static Button ButtonFor(string label)=>new(){Content=label,MinHeight=28,Padding=new Thickness(10,4,10,4),Margin=new Thickness(5,0,0,4)};
    private void Column(string title,string property,double weight)=>results.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
    private async Task ReloadJobsAsync(Guid? id)
    {
        loading=true;pageValid=false;Update();
        results.ItemsSource=null;summary.Text="Reading saved jobs…";
        try
        {
            var list=await Task.Run(()=>store.List(ownerKey,roster.Domain!,roster.BaseDn!,prefix));
            if(closed)return;
            jobs.ItemsSource=list;
            selected=id is Guid key?list.FirstOrDefault(j=>j.Id==key):list.FirstOrDefault();
            jobs.SelectedItem=selected;
            offset=0;
            await RequestRows();
        }
        catch
        {
            if(!closed){jobs.ItemsSource=null;selected=null;pageValid=false;retryEligible=false;
                results.ItemsSource=null;summary.Text="Saved jobs unavailable.";progress.Maximum=1;progress.Value=0;}
            throw;
        }
        finally{loading=false;if(!closed)Update();}
    }

    // At most one SQLite page read at a time. Checkpoints can arrive faster than
    // queries complete; coalesce them and always follow with a fresh final page.
    private Task RequestRows()
    {
        if(closed)return Task.CompletedTask;
        refreshAgain=true;
        if(pageLoad is {IsCompleted:false})return pageLoad;
        return pageLoad=RefreshRowsAsync();
    }

    private async Task RefreshRowsAsync()
    {
        reading=true;Update();
        if(!pageValid){results.ItemsSource=null;summary.Text="Reading saved results…";}
        try
        {
            do
            {
                refreshAgain=false;
                var id=selected?.Id;int requested=offset;var active=ActiveFilter;
                if(id is null)
                {
                    results.ItemsSource=null;summary.Text="No jobs for this operator and scope.";
                    progress.Maximum=1;progress.Value=0;pageValid=true;retryEligible=false;
                    continue;
                }
                try
                {
                    var snapshot=await Task.Run(()=>readPage(id.Value,requested,active));
                    if(closed)return;
                    if(selected?.Id!=id||ActiveFilter!=active||offset!=requested)continue;
                    selected=snapshot.Job;offset=snapshot.Offset;retryEligible=snapshot.CanRetry;pageValid=true;
                    results.ItemsSource=snapshot.Rows;
                    int count=selected.Count(active);
                    string page=count==0?"0 matching":$"{offset+1:N0}–{Math.Min(offset+PageSize,count):N0} of {count:N0} matching";
                    progress.Maximum=Math.Max(1,selected.Total);progress.Value=selected.Processed;
                    summary.Text=$"{selected.Processed:N0}/{selected.Total:N0} processed | {selected.Complete:N0} complete | {selected.NotLenovo:N0} non-Lenovo | {selected.Other:N0} review/skip | {selected.Pending:N0} pending | {page}";
                }
                catch(Exception ex)
                {
                    if(closed)return;
                    if(selected?.Id!=id||ActiveFilter!=active||offset!=requested)continue;
                    pageValid=false;retryEligible=false;results.ItemsSource=null;
                    summary.Text="Saved results unavailable: "+RemoteWmiDiagnostics.SingleLine(ex.Message);
                    progress.Maximum=1;progress.Value=0;
                }
            }while(refreshAgain&&!closed);
        }
        finally{reading=false;if(!closed)Update();}
    }
    private void Update()
    {
        bool idle=operation is null&&!reading&&!loading;
        jobs.IsEnabled=degree.IsEnabled=filter.IsEnabled=idle;
        create.IsEnabled=idle&&targets.Length>0;
        start.IsEnabled=idle&&pageValid&&selected?.Pending>0;
        retry.IsEnabled=idle&&pageValid&&retryEligible;
        pause.IsEnabled=canPause&&operation?.IsCancellationRequested==false;
        previous.IsEnabled=idle&&pageValid&&offset>0;
        next.IsEnabled=idle&&pageValid&&selected is not null&&offset+PageSize<selected.Count(ActiveFilter);
        close.IsEnabled=operation is null;
        dashboard.IsEnabled=pageValid&&selected is not null;
        UpdateHistoryButton();
    }
    private void UpdateHistoryButton()=>history.IsEnabled=operation is null&&!reading&&!loading&&pageValid&&selected is not null&&
        results.SelectedItem is EnterpriseInventoryRow {ObjectGuid:Guid guid}&&guid!=Guid.Empty;
    private void ShowDashboard()
    {
        if(!dashboard.IsEnabled||selected is null)return;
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
        if(!create.IsEnabled||operation is not null||targets.Length==0)return;
        using var token=new CancellationTokenSource();
        operation=token;Update();pause.IsEnabled=false;
        try
        {
            var job=await Task.Run(()=>store.Create(roster,prefix,ownerKey,targets));
            try{await ReloadJobsAsync(job.Id);}
            catch(Exception ex){status.Text="Job saved, but the list could not be reloaded: "+RemoteWmiDiagnostics.SingleLine(ex.Message);return;}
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
            loading=true;
            filter.SelectedItem=EnterpriseInventoryFilter.All;
            try{await ReloadJobsAsync(job.Id);}
            catch(Exception ex){status.Text="Retry job saved, but the list could not be reloaded: "+RemoteWmiDiagnostics.SingleLine(ex.Message);return;}
            status.Text=$"Retry job saved: {job.Total:N0} eligible targets. Original results retained. Select Start / Resume.";
        }
        catch(Exception ex){status.Text="Retry job not created: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{operation=null;Update();}
    }
    private async Task RunAsync()
    {
        if(!start.IsEnabled||operation is not null||selected is null||selected.Pending==0||degree.SelectedItem is not int parallel)return;
        Guid id=selected.Id;
        using var token=new CancellationTokenSource();
        operation=token;canPause=true;Update();
        status.Text="Revalidating the authenticated AD scope before starting pending reads...";
        var updates=new Progress<EnterpriseInventoryProgress>(value=>{
            if(!canPause||!ReferenceEquals(operation,token)||value.Job.Id!=id)return;
            status.Text=token.IsCancellationRequested?"Pausing; checkpoint saved.":value.Reason;
            _=RequestRows();
        });
        try
        {
            var outcome=await Task.Run(()=>runJob(id,parallel,updates,token.Token));
            canPause=false;Update();status.Text=outcome.Reason;
        }
        catch(OperationCanceledException){status.Text="Paused before new reads; saved results retained.";}
        catch(Exception ex){status.Text="Job stopped: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally
        {
            canPause=false;Update();
            await RequestRows();
            operation=null;Update();
        }
    }
}

