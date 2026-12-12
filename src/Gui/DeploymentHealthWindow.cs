using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class DeploymentHealthView:DashboardPane
{
    private readonly TextBox path=new(),hash=new(){MaxLength=64},cli=new(){MaxLength=64};
    private readonly Button browse=Btn("Browse..."),run=Btn("Check"),cancel=Btn("Cancel"),export=Btn("Export JSON..."),close=Btn("Close");
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    private readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly DataGrid grid=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,EnableRowVirtualization=true};
    private readonly ProgressBar progress=new(){Height=5};
    private CancellationTokenSource? operation;private DeploymentHealthReport? report;private bool saving;
    internal DeploymentHealthView(bool embedded=true)
    {
        UseLayoutRounding=true;FontSize=13;
        close.Visibility=embedded?Visibility.Collapsed:Visibility.Visible;
        var root=new Grid{Margin=new Thickness(embedded?6:14)};
        foreach(var h in new[]{GridLength.Auto,new GridLength(2,GridUnitType.Star),new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var fields=new StackPanel();
        fields.Children.Add(new TextBlock{Text="Deployment Health Check",FontSize=24,FontWeight=FontWeights.SemiBold});
        fields.Children.Add(new TextBlock{Text="Read-only local deployment diagnostics. No repair, firmware launch, task execution or SMB test writes.",TextWrapping=TextWrapping.Wrap});
        fields.Children.Add(Field("ReportingPlan.json",path,browse));
        fields.Children.Add(Field("Reviewed plan SHA-256",hash));
        fields.Children.Add(Field("Approved CLI SHA-256",cli));
        root.Children.Add(new ScrollViewer{Content=fields,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        foreach(var (label,property,width) in new[]{("Check","Name",1.4),("Status","Status",.7),("Details","Detail",3d)})
            grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
        Grid.SetRow(grid,1);root.Children.Add(grid);Grid.SetRow(detail,2);root.Children.Add(detail);
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(progress);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
        foreach(var b in new[]{run,cancel,export,close})actions.Children.Add(b);
        footer.Children.Add(actions);Grid.SetRow(footer,3);root.Children.Add(footer);Content=root;
        browse.Click+=(_,_)=>{var picker=new OpenFileDialog{Filter="Reporting plan (*.json)|*.json",CheckFileExists=true};
            if(picker.ShowDialog(DialogOwner)==true)path.Text=picker.FileName;};
        path.TextChanged+=(_,_)=>Reset();hash.TextChanged+=(_,_)=>Reset();cli.TextChanged+=(_,_)=>Reset();
        run.Click+=async(_,_)=>await RunAsync();
        cancel.Click+=(_,_)=>{operation?.Cancel();status.Text="Cancelling; active native calls may need to return.";Update();};
        export.Click+=async(_,_)=>await ExportAsync();close.Click+=(_,_)=>DialogOwner.Close();
        grid.SelectionChanged+=(_,_)=>detail.Text=grid.SelectedItem is DeploymentHealthItem item?
            item.Name+" | "+item.Status+Environment.NewLine+item.Detail+Environment.NewLine+Environment.NewLine+item.Recommendation:
            "Select a check for diagnostic details and recommended action.";
        Reset();
    }
    private static Button Btn(string value)=>new(){Content=value,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static FrameworkElement Field(string label,TextBox box,Button? button=null)
    {
        var panel=new StackPanel{Margin=new Thickness(0,4,0,5)};panel.Children.Add(new TextBlock{Text=label});
        var row=new DockPanel();if(button is not null){DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);}
        row.Children.Add(box);panel.Children.Add(row);return panel;
    }
    private void Reset(){report=null;grid.ItemsSource=null;detail.Clear();status.Text="Choose reviewed plan and trusted digests.";Update();}
    private void Update()
    {
        bool idle=operation is null&&!saving;
        path.IsEnabled=hash.IsEnabled=cli.IsEnabled=browse.IsEnabled=close.IsEnabled=idle;
        run.IsEnabled=idle&&path.Text.Trim().Length>0&&WimReadiness.IsSha256(hash.Text.Trim())&&WimReadiness.IsSha256(cli.Text.Trim());
        cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;export.IsEnabled=idle&&report is not null;progress.IsIndeterminate=!idle;
        SetActivity(!idle);
    }
    private async Task RunAsync()
    {
        if(!run.IsEnabled)return;
        string file=path.Text.Trim(),pin=hash.Text.Trim(),binary=cli.Text.Trim();
        Reset();using var cts=new CancellationTokenSource();operation=cts;Update();
        var observer=new Progress<string>(name=>{if(ReferenceEquals(operation,cts)&&!cts.IsCancellationRequested)status.Text="Checking: "+name;});
        try
        {
            report=await Task.Run(()=>DeploymentHealth.InspectAsync(file,pin,binary,observer,cts.Token));
            grid.ItemsSource=report.Checks;
            status.Text=$"{report.Status} | {report.Checks.Count(c=>c.Status=="Pass")} passed, {report.Checks.Count(c=>c.Status=="Review")} review, {report.Checks.Count(c=>c.Status=="Error")} errors.";
        }
        catch(Exception ex){status.Text="Health check unavailable: "+ex.Message;}
        finally{operation=null;Update();}
    }
    private async Task ExportAsync()
    {
        if(!export.IsEnabled||report is null)return;
        var data=report;
        var picker=new SaveFileDialog{Filter="Health report (*.json)|*.json",AddExtension=true,FileName="Deployment-Health-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(picker.ShowDialog(DialogOwner)!=true)return;
        saving=true;Update();
        try
        {
            await Task.Run(()=>{using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,data,Codec.Json);output.Flush(true);});
            status.Text="Health report exported.";
        }
        catch(Exception ex){status.Text="Export unavailable: "+ex.Message;}
        finally{saving=false;Update();}
    }
}

// Retained compatibility host; the primary application embeds the same pane.
internal sealed class DeploymentHealthWindow:DashboardPaneWindow
{
    public DeploymentHealthWindow():base(new DeploymentHealthView(false),"Deployment Health Check",960,700,560,460){}
}
