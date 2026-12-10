using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class RemoteBatchWindow:Window
{
    private sealed record Row(string Target,string Status,string Model,string Bios,string Password,int Settings,
        RemoteInventoryReport? Result)
    {
        public static Row Pending(string target)=>new(target,"Queued","","","",0,null);
        public static Row From(RemoteInventoryReport result)=>new(result.Target,result.Status,
            result.Inventory?.Model??"",result.Inventory?.BiosVersion??"",
            result.Inventory?.PasswordDescription??"",result.Inventory?.Settings.Length??0,result);
    }
    private readonly string[] targets;
    private readonly ObservableCollection<Row> rows=new();
    private readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true};
    private readonly ComboBox parallelism=new(){Width=65,ItemsSource=new[]{1,2,4,8},SelectedItem=4};
    private readonly ProgressBar progress=new(){Height=8,Minimum=0};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button start=ButtonFor("Start inventory"),cancel=ButtonFor("Cancel queue"),
        export=ButtonFor("Export JSON..."),compliance=ButtonFor("Compliance..."),close=ButtonFor("Close");
    private CancellationTokenSource? operation;
    private RemoteBatchReport? result;

    public RemoteBatchWindow(string[] selected,int initialDegree=RemoteBatchInventory.DefaultParallelism,bool startRequested=false)
    {
        targets=RemoteBatchInventory.Targets(selected);
        parallelism.SelectedItem=initialDegree is 1 or 2 or 4 or 8?initialDegree:RemoteBatchInventory.DefaultParallelism;
        foreach(string target in targets)rows.Add(Row.Pending(target));
        Title="Mass BIOS Inventory";Width=1000;Height=650;MinWidth=520;MinHeight=410;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var height in new[]{GridLength.Auto,new GridLength(2,GridUnitType.Star),
            GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=height});
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Mass BIOS Inventory",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text=targets.Length+" explicitly selected computers. "+RemoteDomainSession.Description+". Read-only Kerberos WMI. Cancelling stops queued targets, not active WMI calls.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        var controls=new WrapPanel{Margin=new Thickness(0,0,0,6)};
        controls.Children.Add(new TextBlock{Text="Parallel queries",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
        controls.Children.Add(parallelism);controls.Children.Add(start);controls.Children.Add(cancel);
        head.Children.Add(controls);root.Children.Add(head);
        Column("Computer","Target",2);Column("Status","Status",1.1);
        Column("Model","Model",1.1);Column("BIOS","Bios",1.2);
        Column("Password state","Password",1.3);Column("Settings","Settings",0.7);
        grid.ItemsSource=rows;
        Grid.SetRow(grid,1);root.Children.Add(grid);
        var activity=new StackPanel{Margin=new Thickness(0,4,0,8)};
        activity.Children.Add(status);activity.Children.Add(progress);
        Grid.SetRow(activity,2);root.Children.Add(activity);
        Grid.SetRow(detail,3);root.Children.Add(detail);
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(compliance);footer.Children.Add(export);footer.Children.Add(close);Grid.SetRow(footer,4);root.Children.Add(footer);
        Content=root;progress.Maximum=targets.Length;
        grid.SelectionChanged+=(_,_)=>ShowDetail();
        start.Click+=async(_,_)=>await RunAsync();
        cancel.Click+=(_,_)=>{operation?.Cancel();cancel.IsEnabled=false;status.Text="Cancelling queued work; waiting for active WMI queries...";};
        export.Click+=(_,_)=>Export();
        compliance.Click+=(_,_)=>{
            if(operation is null&&result is not null)new FleetComplianceWindow(result){Owner=this}.ShowDialog();
        };
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(operation is not null){e.Cancel=true;status.Text="Cancel queue and allow active queries to return before closing.";}};
        status.Text="Ready. Review the explicit target list before starting.";
        if(startRequested)
        {
            // Only the parent's explicit Read BIOS action supplies this flag.
            start.Visibility=Visibility.Collapsed;
            bool started=false;
            Loaded+=async(_,_)=>{if(!started){started=true;await RunAsync();}};
        }
        Update();
    }

    private static Button ButtonFor(string label)=>new(){Content=label,Padding=new Thickness(10,5,10,5),
        Margin=new Thickness(8,0,0,4),MinHeight=28};
    private void Column(string title,string property,double weight)=>grid.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(property),Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
    private void ShowDetail()
    {
        detail.Text=grid.SelectedItem is Row row&&row.Result is not null?
            JsonSerializer.Serialize(row.Result,Codec.Json):"Select a completed row to inspect its inventory and warnings.";
    }
    private void Update()
    {
        bool idle=operation is null;
        start.IsEnabled=idle&&result is null;
        parallelism.IsEnabled=idle&&result is null;
        cancel.IsEnabled=!idle&&operation?.IsCancellationRequested==false;
        export.IsEnabled=compliance.IsEnabled=idle&&result is not null;
        close.IsEnabled=idle;
    }

    private async Task RunAsync()
    {
        if(operation is not null||result is not null||parallelism.SelectedItem is not int degree)return;
        using var source=new CancellationTokenSource();
        operation=source;progress.Value=0;Update();
        status.Text="Reading selected computers...";
        var updates=new Progress<RemoteBatchUpdate>(update=>{
            if(!ReferenceEquals(operation,source))return;
            rows[update.Index]=Row.From(update.Result);
            progress.Value=Math.Max(progress.Value,update.Completed);
            status.Text=source.IsCancellationRequested?
                "Cancelling queue; "+update.Completed+" active/finished queries returned.":
                update.Completed+" / "+update.Total+" queries returned.";
        });
        try
        {
            result=await RemoteBatchInventory.RunAsync(targets,degree,RemoteBiosInventory.Scan,updates,source.Token);
            for(int i=0;i<result.Results.Length;i++)rows[i]=Row.From(result.Results[i]);
            progress.Value=result.Total-result.NotStartedCount;
            status.Text=result.Status+": "+result.CompleteCount+" complete, "+result.NonLenovoCount+
                " non-Lenovo, "+result.IncompleteCount+" incomplete, "+result.NotStartedCount+" not started.";
            ShowDetail();
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+ex.Message;}
        finally{operation=null;Update();}
    }

    private void Export()
    {
        if(operation is not null||result is null)return;
        var picker=new SaveFileDialog{Filter="JSON report (*.json)|*.json",AddExtension=true,
            FileName="BIOS-MassInventory-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json",OverwritePrompt=true};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            using var file=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(file,result,Codec.Json);file.Flush(true);
            status.Text="Report exported. Treat BIOS and directory inventory as internal data.";
        }
        catch(Exception ex){status.Text="Export not completed: "+ex.Message;}
    }
}
