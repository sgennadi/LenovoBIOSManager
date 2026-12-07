using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FleetFirmwareWindow:Window
{
    private sealed record DeviceRow(string Target,string Model,string MachineType,string Windows,string Bios,
        string Status,int Packages,FleetFirmwareRow? Result)
    {
        public static DeviceRow Pending(string target)=>new(target,"","","","","Queued",0,null);
        public static DeviceRow From(FleetFirmwareRow row)=>new(row.Device.Target,row.Device.Model,row.Device.MachineType,
            row.Device.WindowsVersion,row.Device.BiosVersion,row.Status,row.Candidates.Length,row);
    }

    private readonly string[] targets;
    private readonly DataGrid devices=Table(),packages=Table();
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)},
        detail=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly Button check=ButtonFor("Check catalogs"),cancel=ButtonFor("Cancel"),
        cache=ButtonFor("Cache package..."),queue=ButtonFor("Deployment queue..."),export=ButtonFor("Export JSON..."),close=ButtonFor("Close");
    private readonly ProgressBar progress=new(){Height=6};
    private CancellationTokenSource? operation;
    private FleetFirmwareReviewReport? report;
    private bool saving;

    public FleetFirmwareWindow(string[] selected)
    {
        targets=RemoteBatchInventory.Targets(selected);
        Title="Smart BIOS Update - fleet review";Width=980;Height=650;MinWidth=510;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var h in new[]{GridLength.Auto,new GridLength(2,GridUnitType.Star),GridLength.Auto,
            new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=h});
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Smart BIOS Update",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text=targets.Length+" selected computers. Read-only CIM inventory and official Lenovo catalog review. Downloads require an explicit cache action; no installer is launched.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)});
        var actions=new WrapPanel();
        actions.Children.Add(check);actions.Children.Add(cancel);head.Children.Add(actions);
        head.Children.Add(status);head.Children.Add(progress);root.Children.Add(head);
        Column(devices,"Computer","Target",2);Column(devices,"Model","Model",1.2);
        Column(devices,"MT","MachineType",0.6);Column(devices,"Windows","Windows",0.7);
        Column(devices,"BIOS","Bios",1);Column(devices,"Status","Status",1.4);
        Column(devices,"Packages","Packages",0.7);
        Column(packages,"Package","Id",1);Column(packages,"Version","Version",1);
        Column(packages,"Released","ReleaseDate",0.8);Column(packages,"Comparison","Comparison",1.4);
        Column(packages,"Readme","ReadmeUrl",2);
        devices.ItemsSource=targets.Select(DeviceRow.Pending).ToArray();
        Grid.SetRow(devices,1);root.Children.Add(devices);
        Grid.SetRow(detail,2);root.Children.Add(detail);
        Grid.SetRow(packages,3);root.Children.Add(packages);
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(cache);footer.Children.Add(queue);footer.Children.Add(export);footer.Children.Add(close);Grid.SetRow(footer,4);root.Children.Add(footer);Content=root;
        check.Click+=async(_,_)=>await CheckAsync();
        cancel.Click+=(_,_)=>{operation?.Cancel();cancel.IsEnabled=false;status.Text="Cancelling queued work; active CIM queries must return.";};
        export.Click+=async(_,_)=>await ExportAsync();close.Click+=(_,_)=>Close();
        devices.SelectionChanged+=(_,_)=>{ShowDetail();Update();};
        packages.SelectionChanged+=(_,_)=>Update();
        cache.Click+=(_,_)=>{
            if(operation is not null||saving||SelectedCachePackage() is not { } selection)return;
            new FirmwareCacheWindow(selection.Row.Device.MachineType,selection.Row.Device.WindowsVersion,
                selection.Candidate){Owner=this}.ShowDialog();
        };
        queue.Click+=(_,_)=>{
            if(operation is not null||saving)return;
            var selection=SelectedCachePackage();
            var window=selection is { } picked&&report is not null?
                new FirmwareQueueWindow(report,picked.Row.Device.MachineType,picked.Row.Device.WindowsVersion,picked.Candidate):
                new FirmwareQueueWindow();
            window.Owner=this;window.ShowDialog();
        };
        Closing+=(_,e)=>{if(operation is not null||saving)e.Cancel=true;};
        status.Text="Ready. No network query until Check catalogs is selected.";Update();ShowDetail();
    }

    private static Button ButtonFor(string text)=>new(){Content=text,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private static DataGrid Table()=>new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true};
    private static void Column(DataGrid grid,string title,string property,double width)=>grid.Columns.Add(
        new DataGridTextColumn{Header=title,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    private void Update()
    {
        bool idle=operation is null&&!saving;
        check.IsEnabled=close.IsEnabled=idle;export.IsEnabled=idle&&report is not null;
        cache.IsEnabled=idle&&SelectedCachePackage() is not null;
        queue.IsEnabled=idle;
        cancel.IsEnabled=operation is not null&&!operation.IsCancellationRequested;progress.IsIndeterminate=!idle;
    }
    private (FleetFirmwareRow Row,FirmwareCandidate Candidate)? SelectedCachePackage()
    {
        if(report is null||report.Status=="Cancelled"||
            devices.SelectedItem is not DeviceRow row||row.Result is not FleetFirmwareRow result||
            result.Status is not ("ReviewCandidates" or "SameImageCode")||
            packages.SelectedItem is not FirmwareCandidate candidate||
            !result.Candidates.Contains(candidate)||
            result.Candidates.Count(c=>c.Id==candidate.Id)!=1)
            return null;
        return (result,candidate);
    }
    private void ShowDetail()
    {
        if(devices.SelectedItem is DeviceRow row&&row.Result is FleetFirmwareRow result)
        {detail.Text=row.Target+": "+result.Message;packages.ItemsSource=result.Candidates;}
        else{detail.Text="Select a completed computer to inspect catalog candidates.";packages.ItemsSource=null;}
    }
    private async Task CheckAsync()
    {
        if(operation is not null||saving)return;
        using var source=new CancellationTokenSource();
        operation=source;report=null;devices.ItemsSource=targets.Select(DeviceRow.Pending).ToArray();
        status.Text="Reading selected devices and grouping official catalog requests...";ShowDetail();Update();
        try
        {
            report=await FleetFirmwareUpdates.ReviewAsync(targets,cancellation:source.Token);
            devices.ItemsSource=report.Results.Select(DeviceRow.From).ToArray();
            status.Text=report.Status+": "+report.Groups.Length+" catalog groups, "+report.ReviewCount+
                " with candidates for review, "+report.SameImageCount+" matching image codes, "+report.NoCatalogCount+
                " with no catalog candidate, "+report.NotApplicableCount+" not applicable, "+report.IncompleteCount+" incomplete.";
        }
        catch(Exception ex){status.Text="Review unavailable: "+ex.GetType().Name;}
        finally{operation=null;ShowDetail();Update();}
    }
    private async Task ExportAsync()
    {
        if(operation is not null||saving||report is null)return;
        var snapshot=report;
        var picker=new SaveFileDialog{Filter="JSON report (*.json)|*.json",AddExtension=true,
            FileName="Fleet-Firmware-Review-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json"};
        if(picker.ShowDialog(this)!=true)return;
        saving=true;Update();
        try
        {
            await Task.Run(()=>{
                using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,snapshot,Codec.Json);output.Flush(true);
            });
            status.Text="Review exported. This report does not authorize any firmware installation.";
        }
        catch(Exception ex){status.Text="Export not completed: "+ex.Message;}
        finally{saving=false;Update();}
    }
}
