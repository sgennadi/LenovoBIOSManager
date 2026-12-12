using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LenovoBiosManager.Core;
using Microsoft.Win32;

namespace LenovoBiosManager.Gui;

internal sealed class ProfileObservationDashboardView:DashboardPane
{
    private readonly TextBox manifest=new(){IsReadOnly=true},hash=new(){MaxLength=64},folder=new(){IsReadOnly=true},search=new(){MinWidth=120};
    private readonly ComboBox filter=new(){ItemsSource=new[]{"All statuses","ObservedMatched","Differences","Unavailable","Waiting","ConflictingReports","PlanBlocked","PlanNotStarted"},SelectedIndex=0,MinWidth=130};
    private FleetProfileObservationDashboard? snapshot;
    private readonly DataGrid settingGrid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true};
    private readonly Button load=new(){Content="Select manifest..."},browse=new(){Content="Select folder..."},refresh=new(){Content="Import reports"},
        setup=new(){Content="Reporting setup..."},export=new(){Content="Export JSON..."};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,4)};
    private readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true};
    internal ProfileObservationDashboardView()
    {
        var root=new DockPanel{Margin=new Thickness(10)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="BIOS profile observations",FontSize=20,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="Import device-bound readback reports for an independently pinned manifest. Matching observations do not prove a successful write or reboot.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        AddField(top,"Approved manifest",manifest,load);
        AddField(top,"Independent manifest SHA-256",hash,null);
        AddField(top,"Central report folder",folder,browse);
        refresh.HorizontalAlignment=HorizontalAlignment.Left;refresh.Padding=new Thickness(10,4,10,4);
        var actions=new WrapPanel();actions.Children.Add(refresh);setup.Margin=new Thickness(6,0,0,0);actions.Children.Add(setup);
        actions.Children.Add(export);export.Margin=new Thickness(6,0,0,0);
        top.Children.Add(actions);top.Children.Add(status);
        var filters=new WrapPanel{Margin=new Thickness(0,4,0,4)};
        filters.Children.Add(new TextBlock{Text="Search",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)});
        filters.Children.Add(search);filter.Margin=new Thickness(8,0,0,0);filters.Children.Add(filter);top.Children.Add(filters);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        foreach(var (label,property,width) in new[]{("Computer","Target",2d),("Status","Status",1.4),("Matched","Matched",0.7),("Total","Total",0.7),("Observed UTC","CapturedUtc",1.5)})
            grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
        var tables=new Grid();
        tables.RowDefinitions.Add(new RowDefinition{Height=new GridLength(2,GridUnitType.Star),MinHeight=45});
        tables.RowDefinitions.Add(new RowDefinition{Height=new GridLength(6)});
        tables.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star),MinHeight=45});
        tables.Children.Add(grid);
        var splitter=new GridSplitter{Height=6,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext};
        Grid.SetRow(splitter,1);tables.Children.Add(splitter);
        settingGrid.Columns.Add(new DataGridTextColumn{Header="Selected computer / setting",Binding=new Binding("Name"),Width=new DataGridLength(2,DataGridLengthUnitType.Star)});
        settingGrid.Columns.Add(new DataGridTextColumn{Header="Observation",Binding=new Binding("Status"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        Grid.SetRow(settingGrid,2);tables.Children.Add(settingGrid);
        root.Children.Add(tables);Content=root;
        grid.SelectionChanged+=(_,_)=>settingGrid.ItemsSource=(grid.SelectedItem as FleetProfileObservationRow)?.Settings;
        search.TextChanged+=(_,_)=>Render();filter.SelectionChanged+=(_,_)=>Render();
        export.Click+=(_,_)=>Export();
        load.Click+=(_,_)=>{var picker=new OpenFileDialog{Filter="Fleet manifest (*.json)|*.json",CheckFileExists=true};if(picker.ShowDialog(DialogOwner)==true){hash.Clear();manifest.Text=picker.FileName;}};
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Choose profile observation report folder"};if(picker.ShowDialog(DialogOwner)==true)folder.Text=picker.FolderName;};
        foreach(var field in new[]{manifest,hash,folder})field.TextChanged+=(_,_)=>{snapshot=null;Render();status.Text="No current observation snapshot.";Update();};
        refresh.Click+=async(_,_)=>await RefreshAsync();
        setup.Click+=(_,_)=>{if(!IsActive)new ProfileReportingWindow(manifest.Text,hash.Text.Trim(),folder.Text){Owner=DialogOwner}.ShowDialog();};
        SetId(manifest,"ProfileObservationManifest");SetId(hash,"ProfileObservationHash");
        SetId(folder,"ProfileObservationFolder");SetId(refresh,"ImportProfileObservations");
        status.Text="Select an approved manifest and report folder.";Update();
    }
    private static void AddField(Panel panel,string title,TextBox input,Button? button)
    {
        panel.Children.Add(new TextBlock{Text=title,Margin=new Thickness(0,3,0,2)});
        var row=new DockPanel{Margin=new Thickness(0,0,0,5)};
        if(button is not null){button.Padding=new Thickness(8,3,8,3);button.Margin=new Thickness(5,0,0,0);DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);}
        row.Children.Add(input);panel.Children.Add(row);
    }
    private void Update()
    {
        bool idle=!IsActive;
        load.IsEnabled=browse.IsEnabled=hash.IsEnabled=setup.IsEnabled=idle;
        refresh.IsEnabled=idle&&manifest.Text.Length>0&&folder.Text.Length>0&&WimReadiness.IsSha256(hash.Text.Trim());
        export.IsEnabled=idle&&snapshot is not null;
    }
    private void Render()
    {
        var target=(grid.SelectedItem as FleetProfileObservationRow)?.Target;
        var rows=snapshot?.Devices.Where(r=>r.Target.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)&&
            (filter.SelectedIndex<=0||Equals(filter.SelectedItem,r.Status))).ToArray();
        grid.ItemsSource=rows;
        if(rows is not null&&target is not null)grid.SelectedItem=rows.FirstOrDefault(r=>r.Target==target);
    }
    private void Export()
    {
        if(IsActive||snapshot is null)return;
        var picker=new SaveFileDialog{Filter="JSON dashboard (*.json)|*.json",FileName="BIOS-Profile-Dashboard-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(picker.ShowDialog(DialogOwner)!=true)return;
        try
        {
            using var stream=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            System.Text.Json.JsonSerializer.Serialize(stream,new{ManifestSha256=hash.Text.Trim(),ExportedUtc=DateTimeOffset.UtcNow,Snapshot=snapshot},Codec.Json);
            stream.Flush(true);status.Text="Dashboard snapshot exported (observations are not authenticated).";
        }
        catch(Exception ex){status.Text="Export failed: "+ex.GetType().Name;}
    }
    private async Task RefreshAsync()
    {
        if(!refresh.IsEnabled||IsActive)return;
        string path=manifest.Text,pin=hash.Text.Trim(),source=folder.Text;
        SetActivity(true);Update();status.Text="Importing profile observations...";
        try
        {
            var result=await Task.Run(()=>{
                using var input=File.OpenRead(path);
                var approved=FleetProfileDeployment.LoadApproved(input,pin);
                return FleetProfileObservations.Import(source,approved,pin,DateTimeOffset.UtcNow);
            });
            snapshot=result;Render();
            status.Text=$"{result.Devices.Length} devices | {result.Devices.Count(d=>d.Status=="ObservedMatched")} observed matched | {result.Devices.Count(d=>d.Status=="Waiting")} waiting | {result.RejectedFiles} rejected reports"+
                (result.Truncated?" | Import limit reached; incomplete snapshot":"")+" | Observations are not authenticated.";
        }
        catch(Exception ex){status.Text="Import failed: "+ex.GetType().Name+". Previous snapshot retained if available.";}
        finally{SetActivity(false);Update();}
    }
}
