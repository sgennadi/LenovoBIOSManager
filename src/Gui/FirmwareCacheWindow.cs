using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareCacheWindow:Window
{
    private readonly string machineType,windowsVersion;
    private readonly FirmwareCandidate candidate;
    private readonly TextBox hash=new(){MaxLength=64,Margin=new Thickness(0,4,0,8)},
        signer=new(){MaxLength=64,Margin=new Thickness(0,4,0,8)},
        destination=new(){Margin=new Thickness(0,4,0,8)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    private readonly ProgressBar bar=new(){Height=8,Minimum=0,Maximum=100};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=70};
    private readonly StackPanel fields=new();
    private readonly Button start=ButtonFor("Prepare cache"),cancel=ButtonFor("Cancel"),close=ButtonFor("Close");
    private CancellationTokenSource? operation;

    public FirmwareCacheWindow(string machineType,string windowsVersion,FirmwareCandidate candidate)
    {
        this.machineType=machineType;this.windowsVersion=windowsVersion;this.candidate=candidate;
        Title="Smart BIOS Update - verified package cache";
        Width=720;Height=650;MinWidth=460;MinHeight=400;UseLayoutRounding=true;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        fields.Children.Add(new TextBlock{Text="Prepare verified cache",FontSize=22,FontWeight=FontWeights.SemiBold});
        fields.Children.Add(new TextBlock{Text=$"Machine type {machineType} | Windows {windowsVersion} | {candidate.Id} | {candidate.Version}",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)});
        fields.Children.Add(new TextBlock{Text="Use independently trusted SHA-256 pins for the package and signing certificate (not the SHA-1 thumbprint). Choose a dedicated local NTFS directory with trusted write permissions. Cached files are checked again on every use. No installer is launched.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        fields.Children.Add(new TextBlock{Text="Package SHA-256"});fields.Children.Add(hash);
        fields.Children.Add(new TextBlock{Text="Signing certificate SHA-256"});fields.Children.Add(signer);
        fields.Children.Add(new TextBlock{Text="Existing local cache directory"});
        var row=new DockPanel();
        var browse=ButtonFor("Browse...");
        DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(destination);
        browse.Click+=(_,_)=>{
            var picker=new OpenFolderDialog{Title="Choose an administrator-controlled local NTFS cache"};
            if(picker.ShowDialog(this)==true)destination.Text=picker.FolderName;
        };
        fields.Children.Add(row);
        root.Children.Add(new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var controls=new StackPanel{Margin=new Thickness(0,8,0,8)};
        controls.Children.Add(status);controls.Children.Add(bar);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var button in new[]{start,cancel,close})buttons.Children.Add(button);
        controls.Children.Add(buttons);Grid.SetRow(controls,1);root.Children.Add(controls);
        Grid.SetRow(report,2);root.Children.Add(report);Content=root;
        hash.TextChanged+=(_,_)=>Update();signer.TextChanged+=(_,_)=>Update();destination.TextChanged+=(_,_)=>Update();
        start.Click+=async(_,_)=>await RunAsync();
        cancel.Click+=(_,_)=>{operation?.Cancel();status.Text="Cancelling; active Windows trust verification must return.";Update();};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(operation is not null)e.Cancel=true;};
        status.Text="Ready. Enter trusted pins and choose a cache directory.";Update();
    }

    private static Button ButtonFor(string text)=>new(){Content=text,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private void Update()
    {
        bool idle=operation is null;
        start.IsEnabled=idle&&WimReadiness.IsSha256(hash.Text.Trim())&&WimReadiness.IsSha256(signer.Text.Trim())&&
            !string.IsNullOrWhiteSpace(destination.Text);
        fields.IsEnabled=close.IsEnabled=idle;
        cancel.IsEnabled=!idle&&operation?.IsCancellationRequested==false;
    }

    private async Task RunAsync()
    {
        if(operation is not null||!start.IsEnabled)return;
        string digest=hash.Text.Trim(),certificate=signer.Text.Trim(),folder=destination.Text.Trim();
        using var source=new CancellationTokenSource();
        operation=source;report.Clear();bar.Value=0;bar.IsIndeterminate=true;
        status.Text="Refreshing target catalog...";Update();
        var progress=new Progress<TransferProgress>(p=>{
            if(!ReferenceEquals(operation,source)||source.IsCancellationRequested)return;
            bar.IsIndeterminate=p.TotalBytes==0;
            if(p.TotalBytes>0)bar.Value=p.Percent;
            status.Text=p.TotalBytes>0?$"{p.Stage}: {p.Percent:F1}%":p.Stage;
        });
        try
        {
            var result=await Task.Run(()=>FirmwarePackageCache.PrepareAsync(machineType,windowsVersion,candidate.Id,
                digest,certificate,folder,progress,source.Token,candidate));
            report.Text=JsonSerializer.Serialize(result,Codec.Json);
            status.Text=result.Status+": "+result.Message;
            bar.Value=result.Status is "CachedForReview" or "ReusedForReview"?100:0;
        }
        catch(Exception ex){status.Text="Cache unavailable: "+ex.Message;bar.Value=0;}
        finally{operation=null;bar.IsIndeterminate=false;Update();}
    }
}
