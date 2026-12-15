using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

// Local reports only. Never construct a directory roster or start a worker from this pane.
internal sealed class SavedInventoryView : DashboardPane
{
    private readonly Func<EnterpriseInventoryStore> open;
    private readonly Func<string> currentOwner;
    private readonly ComboBox scopes=new(){MinWidth=125,MaxDropDownHeight=300};
    private readonly DataGrid jobs=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true,EnableColumnVirtualization=true,
        HeadersVisibility=DataGridHeadersVisibility.Column};
    private readonly Button refresh=ButtonFor("Refresh"),show=ButtonFor("Fleet dashboard");
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,4)};
    private EnterpriseInventoryStore? store;
    private string? owner;
    private int generation;
    private bool loading;

    internal SavedInventoryView(Func<EnterpriseInventoryStore>? open=null,Func<string>? currentOwner=null)
    {
        this.open=open??RemoteBiosInventory.OpenSavedInventory;
        this.currentOwner=currentOwner??RemoteBiosInventory.EnterpriseOwnerKey;
        var root=new DockPanel{Margin=new Thickness(8)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="Saved inventory",FontSize=22,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Local jobs for this operator. Select a scope and a job to review its saved results.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});
        var bar=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var caption=new TextBlock{Text="AD scope",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
        bar.Children.Add(caption);DockPanel.SetDock(refresh,Dock.Right);bar.Children.Add(refresh);bar.Children.Add(scopes);
        header.Children.Add(bar);DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new DockPanel{Margin=new Thickness(0,6,0,0)};
        DockPanel.SetDock(show,Dock.Right);footer.Children.Add(show);footer.Children.Add(status);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        Add("Created UTC","CreatedUtc",170,"yyyy-MM-dd HH:mm:ss");
        Add("Targets","Total",80);Add("Complete","Complete",95);Add("Review / skip","Other",115);
        Add("Pending","Pending",90);Add("Non-Lenovo","NotLenovo",110);Add("Job ID","Id",290,null);
        root.Children.Add(jobs);Content=root;
        SetId(scopes,"SavedInventoryScopes");SetId(jobs,"SavedInventoryJobs");SetId(refresh,"SavedInventoryRefresh");
        SetId(show,"SavedInventoryOpen");SetId(status,"SavedInventoryStatus");
        System.Windows.Automation.AutomationProperties.SetName(scopes,"AD scope");
        scopes.SelectionChanged+=async(_,_)=>{if(!loading)await ReloadAsync(scopes.SelectedItem as EnterpriseDashboardScope);};
        jobs.SelectionChanged+=(_,_)=>UpdateButtons();
        refresh.Click+=async(_,_)=>await ReloadAsync(scopes.SelectedItem as EnterpriseDashboardScope);
        show.Click+=(_,_)=>OpenSelected();
        IsVisibleChanged+=async(_,_)=>{if(IsVisible)await ReloadAsync(null);else Clear();};
        UpdateButtons();
    }
    private static Button ButtonFor(string label)=>new(){Content=label,Padding=new Thickness(10,4,10,4),Margin=new Thickness(6,0,0,0)};
    private void Add(string header,string name,int width,string? format="N0")=>jobs.Columns.Add(new DataGridTextColumn{
        Header=header,Binding=new Binding(name){StringFormat=format},Width=new DataGridLength(width)});
    private void UpdateButtons()
    {
        scopes.IsEnabled=!loading&&scopes.Items.Count>0;
        refresh.IsEnabled=!loading;
        show.IsEnabled=!loading&&jobs.SelectedItem is EnterpriseInventoryJob;
    }
    private void Clear()
    {
        generation++;loading=true;store=null;owner=null;
        jobs.ItemsSource=null;scopes.ItemsSource=null;scopes.ToolTip=null;status.Text="";
        loading=false;UpdateButtons();
    }
    private async Task ReloadAsync(EnterpriseDashboardScope? requested)
    {
        if(loading||!IsVisible)return;
        var selected=(jobs.SelectedItem as EnterpriseInventoryJob)?.Id;
        int ticket=++generation;
        loading=true;jobs.ItemsSource=null;store=null;owner=null;UpdateButtons();
        status.Text="Reading local jobs…";
        try
        {
            string key=currentOwner();
            var result=await Task.Run(()=>{
                var source=open();
                var choices=source.DashboardScopes(key);
                var scope=choices.FirstOrDefault(x=>x==requested)??choices.FirstOrDefault();
                var list=scope is null?Array.Empty<EnterpriseInventoryJob>():source.List(key,scope.Domain,scope.BaseDn,scope.Prefix);
                return (source,choices,scope,list);
            });
            if(ticket!=generation)return;
            if(currentOwner()!=key){Clear();return;}
            owner=key;store=result.source;scopes.ItemsSource=result.choices;
            scopes.SelectedItem=result.scope;scopes.ToolTip=result.scope?.ToString();
            jobs.ItemsSource=result.list;
            jobs.SelectedItem=result.list.FirstOrDefault(j=>j.Id==selected)??result.list.FirstOrDefault();
            status.Text=result.list.Length==0?"No saved jobs for this operator.":$"{result.list.Length:N0} jobs in the selected scope";
        }
        catch(Exception ex)
        {
            if(ticket!=generation)return;
            scopes.ItemsSource=null;scopes.ToolTip=null;
            status.Text=RemoteWmiDiagnostics.SingleLine(ex.Message);
        }
        finally{if(ticket==generation){loading=false;UpdateButtons();}}
    }
    private void OpenSelected()
    {
        if(loading||store is null||owner is null||jobs.SelectedItem is not EnterpriseInventoryJob job)return;
        try
        {
            if(currentOwner()!=owner||owner!=job.OwnerKey){Clear();status.Text="Session changed. Refresh saved jobs.";return;}
            new EnterpriseFirmwareDashboardWindow(store,job.Id,owner){Owner=DialogOwner}.ShowDialog();
        }
        catch(Exception ex){status.Text=RemoteWmiDiagnostics.SingleLine(ex.Message);}
    }
    internal override void Shutdown()=>Clear();
}
