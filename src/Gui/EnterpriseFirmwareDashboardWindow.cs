using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class EnterpriseFirmwareDashboardWindow : Window
{
    private const int PageSize=100;
    private readonly EnterpriseInventoryStore store;
    private readonly Guid jobId;
    private readonly string ownerKey;
    private readonly ComboBox group=new(){ItemsSource=Enum.GetValues<EnterpriseDashboardGroup>(),
        SelectedItem=EnterpriseDashboardGroup.Status,MinWidth=150};
    private readonly TextBlock scope=Line(),summary=Line(),note=Line(),page=Line();
    private readonly DataGrid grid=new(){AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,
        CanUserSortColumns=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,
        HeadersVisibility=DataGridHeadersVisibility.Column};
    private readonly DataGridTextColumn label=Column("Label",2),detail=Column("Detail",2);
    private readonly Button previous=ActionButton("Previous"),next=ActionButton("Next"),
        refresh=ActionButton("Refresh"),close=ActionButton("Close");
    private int offset;
    private bool closed;

    internal EnterpriseFirmwareDashboardWindow(EnterpriseInventoryStore store,Guid jobId,string ownerKey)
    {
        this.store=store;this.jobId=jobId;this.ownerKey=ownerKey;
        Title="Fleet dashboard | "+UiBrand.Version;Icon=UiBrand.Icon;
        Width=920;Height=590;MinWidth=520;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new Grid{Margin=new Thickness(14)};
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="Fleet dashboard",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(scope);
        summary.FontWeight=FontWeights.SemiBold;heading.Children.Add(summary);
        var controls=new WrapPanel{Margin=new Thickness(0,6,0,0)};
        controls.Children.Add(new TextBlock{Text="Group by",Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center});
        controls.Children.Add(group);controls.Children.Add(refresh);
        heading.Children.Add(controls);heading.Children.Add(note);
        root.Children.Add(DialogLayout.TopForm(this,heading));
        var devices=Column("Devices",1);devices.Binding=new Binding("Devices"){StringFormat="N0"};
        grid.Columns.Add(label);grid.Columns.Add(detail);grid.Columns.Add(devices);
        grid.Columns.Add(new DataGridTextColumn{Header="Share",Binding=new Binding("Share"){StringFormat="P1"},
            MinWidth=80,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        Grid.SetRow(grid,1);root.Children.Add(grid);
        var footer=new StackPanel();
        footer.Children.Add(page);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var item in new[]{previous,next,close})buttons.Children.Add(item);
        footer.Children.Add(buttons);Grid.SetRow(footer,2);root.Children.Add(footer);Content=root;
        foreach(var (element,id) in new (DependencyObject,string)[]{
            (group,"Group"),(grid,"Rows"),(page,"Page"),(previous,"Previous"),(next,"Next"),(refresh,"Refresh")})
            AutomationProperties.SetAutomationId(element,"FleetDashboard"+id);
        AutomationProperties.SetName(group,"Group by");
        Loaded+=async(_,_)=>await LoadPageAsync(0);
        group.SelectionChanged+=async(_,_)=>await LoadPageAsync(0);
        previous.Click+=async(_,_)=>await LoadPageAsync(Math.Max(0,offset-PageSize));
        next.Click+=async(_,_)=>await LoadPageAsync(offset+PageSize);
        refresh.Click+=async(_,_)=>await LoadPageAsync(0);
        close.Click+=(_,_)=>Close();
        Closed+=(_,_)=>closed=true;
    }

    private static TextBlock Line()=>new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
    private static Button ActionButton(string text)=>new(){Content=text,MinHeight=28,
        Padding=new Thickness(10,4,10,4),Margin=new Thickness(6,0,0,0)};
    private static DataGridTextColumn Column(string field,int weight)=>new(){Header=field,Binding=new Binding(field),
        MinWidth=88,Width=new DataGridLength(weight,DataGridLengthUnitType.Star)};

    private async Task LoadPageAsync(int requested)
    {
        if(closed||group.SelectedItem is not EnterpriseDashboardGroup view)return;
        group.IsEnabled=refresh.IsEnabled=previous.IsEnabled=next.IsEnabled=false;
        grid.ItemsSource=null;page.Text="Reading saved inventory…";
        label.Header=view switch{
            EnterpriseDashboardGroup.Models or EnterpriseDashboardGroup.Firmware=>"Model",
            EnterpriseDashboardGroup.Changes=>"BIOS comparison",_=>"Status"};
        detail.Visibility=view is EnterpriseDashboardGroup.Firmware or EnterpriseDashboardGroup.Diagnostics?
            Visibility.Visible:Visibility.Collapsed;
        detail.Header=view==EnterpriseDashboardGroup.Firmware?"BIOS version":"HRESULT";
        note.Text=view switch{
            EnterpriseDashboardGroup.Status=>"All targets in this job. Saved results do not indicate current connectivity.",
            EnterpriseDashboardGroup.Diagnostics=>"Review and skipped results only. Each code is grouped by status.",
            EnterpriseDashboardGroup.Changes=>"Lenovo reads compared with the last known BIOS for the same AD identity and scope. A change does not confirm an update.",
            _=>"Complete and partial Lenovo reads only. Missing values are grouped separately."};
        try
        {
            var report=await Task.Run(()=>store.Dashboard(jobId,ownerKey,view,requested,PageSize));
            if(closed)return;
            offset=requested;
            var job=report.Job;
            scope.Text=$"{job.Domain}  |  Job created {job.CreatedUtc:yyyy-MM-dd HH:mm:ss} UTC  |  {job.Id.ToString("N")[..8]}";
            scope.ToolTip=$"{job.BaseDn}\nPrefix: {job.Prefix}\nJob: {job.Id}";
            summary.Text=$"{job.Total:N0} targets   ·   {job.Complete:N0} complete   ·   {job.NotLenovo:N0} non-Lenovo   ·   {job.Other:N0} review/skip   ·   {job.Pending:N0} pending";
            grid.ItemsSource=report.Rows.Select(row=>new{row.Label,row.Detail,row.Devices,
                Share=(double)row.Devices/Math.Max(1,report.IncludedDevices)}).ToArray();
            string range=report.Rows.Length==0?"No groups on this page":
                $"Groups {offset+1:N0}–{offset+report.Rows.Length:N0} of {report.TotalGroups:N0}";
            page.Text=$"{range}   ·   {report.IncludedDevices:N0} included devices   ·   Snapshot {report.SnapshotUtc:HH:mm:ss} UTC";
            previous.IsEnabled=offset>0;next.IsEnabled=offset+PageSize<report.TotalGroups;
        }
        catch(Exception ex)
        {
            scope.Text=summary.Text="";
            page.Text="Dashboard unavailable. "+RemoteWmiDiagnostics.SingleLine(ex.Message);
        }
        finally{if(!closed)group.IsEnabled=refresh.IsEnabled=true;}
    }
}
