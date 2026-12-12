using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class PilotDashboardView:DashboardPane
{
    private PilotDashboardSnapshot? snapshot;
    private CancellationTokenSource? operation;
    private bool busy;
    private readonly TextBox folder=new(){MinWidth=140},search=new(){MinWidth=140};
    private readonly ComboBox kind=new(){ItemsSource=new[]{"All","Hardware","Domain"},SelectedIndex=0,MinWidth=100},
        filter=new(){ItemsSource=new[]{"All","Observed","ReviewRequired","Blocked","NotTargeted","NotLenovo","Unavailable"},SelectedIndex=0,MinWidth=120};
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,5,0,6)},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,4)};
    private readonly Button browse=Btn("Browse..."),refresh=Btn("Import reports"),cancel=Btn("Cancel"),
        export=Btn("Export JSON..."),acceptance=Btn("Pilot acceptance..."),close=Btn("Close");
    private readonly DataGrid reports=GridFor(),models=GridFor(),issues=GridFor();
    private readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=55};
    internal PilotDashboardView(bool embedded=true)
    {
        UseLayoutRounding=true;FontSize=13;
        close.Visibility=embedded?Visibility.Collapsed:Visibility.Visible;
        var root=new Grid{Margin=new Thickness(embedded?6:14)};
        foreach(var h in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Pilot Results",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Unsigned report observations, not unique computers or approval for Stable.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)});
        var path=new DockPanel();DockPanel.SetDock(browse,Dock.Right);path.Children.Add(browse);path.Children.Add(folder);head.Children.Add(path);
        head.Children.Add(summary);root.Children.Add(head);
        var controls=new WrapPanel();controls.Children.Add(refresh);controls.Children.Add(cancel);
        controls.Children.Add(LabelFor("Type",kind));controls.Children.Add(LabelFor("Status",filter));controls.Children.Add(LabelFor("Search",search));
        Grid.SetRow(controls,1);root.Children.Add(controls);
        Col(reports,"Type","Kind",.8);Col(reports,"Status","Status",1.3);Col(reports,"Model","Model",1.1);
        Col(reports,"BIOS","Bios",.8);Col(reports,"App version","ApplicationVersion",1.2);
        Col(reports,"Collected","CapturedUtc",1.4);Col(reports,"Source","Source",1.2);
        Col(models,"Model","Model",2);Col(models,"BIOS","Bios",1.4);Col(models,"Reports","Reports",1);
        Col(models,"Observed","Observed",1);Col(models,"Needs review","NeedsReview",1);
        Col(issues,"File","Source",1);Col(issues,"Reason","Reason",2);
        var reportView=new Grid();
        reportView.RowDefinitions.Add(new RowDefinition{Height=new GridLength(3,GridUnitType.Star)});
        reportView.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        reportView.Children.Add(reports);Grid.SetRow(detail,1);reportView.Children.Add(detail);
        var tabs=new TabControl();tabs.Items.Add(new TabItem{Header="Reports",Content=reportView});
        tabs.Items.Add(new TabItem{Header="Models / BIOS",Content=models});
        tabs.Items.Add(new TabItem{Header="Import diagnostics",Content=issues});
        tabs.Items.Add(new TabItem{Header="Stable review",Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new TextBlock{
            Margin=new Thickness(10),TextWrapping=TextWrapping.Wrap,Text="Manual acceptance still required.\n\nPhysical Lenovo read/write and reboot verification\nActual 100/150/200% DPI\nExact package and recovery review\nWinPE, Secure Boot and BitLocker recovery\nLive AD/Kerberos and server-side SMB identity/encryption\nEffective client isolation and delivery recovery\nReporting task and application update/rollback\n\nThis dashboard cannot authenticate reports, correlate computers or approve a Stable release."}}});
        Grid.SetRow(tabs,2);root.Children.Add(tabs);
        var footer=new StackPanel();footer.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};actions.Children.Add(acceptance);actions.Children.Add(export);actions.Children.Add(close);footer.Children.Add(actions);
        Grid.SetRow(footer,3);root.Children.Add(footer);Content=root;
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Choose dedicated pilot report folder"};if(picker.ShowDialog(DialogOwner)==true)folder.Text=picker.FolderName;};
        folder.TextChanged+=(_,_)=>{snapshot=null;UpdateView();status.Text="Select Import reports.";Update();};
        refresh.Click+=async(_,_)=>await ImportAsync();
        cancel.Click+=(_,_)=>{operation?.Cancel();status.Text="Cancelling import...";Update();};
        export.Click+=async(_,_)=>await ExportAsync();
        acceptance.Click+=(_,_)=>{if(!busy)new PilotAcceptanceWindow(){Owner=DialogOwner}.ShowDialog();};
        close.Click+=(_,_)=>DialogOwner.Close();
        kind.SelectionChanged+=(_,_)=>ApplyFilter();filter.SelectionChanged+=(_,_)=>ApplyFilter();search.TextChanged+=(_,_)=>ApplyFilter();
        reports.SelectionChanged+=(_,_)=>ShowDetails();
        SetId(folder,"PilotReportFolder");SetId(refresh,"ImportPilotReports");SetId(summary,"PilotReportSummary");
        UpdateView();Update();status.Text="Choose a dedicated folder and import. No automatic network connection.";
    }
    private static Button Btn(string title)=>new(){Content=title,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static DataGrid GridFor()=>new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Single};
    private static void Col(DataGrid grid,string title,string path,double width)=>grid.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(path),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    private static FrameworkElement LabelFor(string title,FrameworkElement input)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,8,4)};
        var label=new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
        DockPanel.SetDock(label,Dock.Left);row.Children.Add(label);row.Children.Add(input);return row;
    }
    private void Update()
    {
        browse.IsEnabled=folder.IsEnabled=close.IsEnabled=acceptance.IsEnabled=!busy;
        refresh.IsEnabled=!busy&&!string.IsNullOrWhiteSpace(folder.Text);
        export.IsEnabled=!busy&&snapshot is not null;
        cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;
        SetActivity(busy);
    }
    private void UpdateView()
    {
        summary.Text=snapshot is null?"No imported reports. Manual acceptance required.":
            $"{snapshot.Reports.Length} reports | {snapshot.HardwareReports} hardware | {snapshot.DomainReports} domain | {snapshot.Observed} observed | {snapshot.NeedsReview} non-observed | {snapshot.Issues.Length} import issues";
        models.ItemsSource=snapshot?.Models;issues.ItemsSource=snapshot?.Issues;ApplyFilter();
    }
    private void ApplyFilter()
    {
        string t=kind.SelectedItem as string??"All",s=filter.SelectedItem as string??"All",term=search.Text.Trim();
        reports.ItemsSource=snapshot?.Reports.Where(r=>(t=="All"||r.Kind==t)&&(s=="All"||r.Status==s)&&
            (term.Length==0||new[]{r.Model,r.Bios,r.ApplicationVersion,r.Source,r.Details}.Any(v=>v?.Contains(term,StringComparison.OrdinalIgnoreCase)==true))).ToArray();
        ShowDetails();
    }
    private void ShowDetails()
    {
        detail.Text=reports.SelectedItem is PilotDashboardRow r?
            r.Context+" | "+r.Status+Environment.NewLine+r.Details+Environment.NewLine+"SHA-256: "+r.Sha256:
            "Select a report for details. Observed is not hardware acceptance.";
    }
    private async Task ImportAsync()
    {
        if(busy)return;
        string path=folder.Text.Trim();
        using var cts=new CancellationTokenSource();operation=cts;busy=true;Update();
        status.Text="Importing pilot reports...";
        try
        {
            snapshot=await Task.Run(()=>PilotDashboard.Import(path,DateTimeOffset.UtcNow,cts.Token));
            UpdateView();
            status.Text=$"{snapshot.Duplicates} byte-identical duplicates excluded. "+(snapshot.Truncated?"File limit reached; results incomplete. ":"")+"Manual acceptance required.";
        }
        catch(OperationCanceledException){status.Text="Import cancelled; previous snapshot retained if available.";}
        catch(Exception ex){status.Text="Import unavailable ("+ex.GetType().Name+"); previous snapshot retained if available.";}
        finally{operation=null;busy=false;Update();}
    }
    private async Task ExportAsync()
    {
        if(busy||snapshot is null)return;
        var data=snapshot;
        var picker=new SaveFileDialog{Filter="JSON snapshot (*.json)|*.json",AddExtension=true,
            FileName="Pilot-Dashboard-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(picker.ShowDialog(DialogOwner)!=true)return;
        busy=true;Update();
        try
        {
            await Task.Run(()=>{using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,data,Codec.Json);output.Flush(true);});
            status.Text="Full imported snapshot exported; review identity metadata and filenames before sharing.";
        }
        catch(Exception ex){status.Text="Export failed ("+ex.GetType().Name+"). Existing files are not overwritten.";}
        finally{busy=false;Update();}
    }
}

// Retained compatibility host; the primary application embeds the same pane.
internal sealed class PilotDashboardWindow:DashboardPaneWindow
{
    public PilotDashboardWindow():base(new PilotDashboardView(false),"Pilot Results Dashboard",1060,700,640,480){}
}
