using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareDownloadWindow:Window
{
    private readonly FirmwareCatalogReport catalog;
    private readonly ComboBox packages=new(){Margin=new Thickness(0,4,0,8)};
    private readonly TextBox hash=new(){MaxLength=64,Margin=new Thickness(0,4,0,8)};
    private readonly TextBox destination=new(){Margin=new Thickness(0,4,0,8),Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    private readonly ProgressBar bar=new(){Height=8,Minimum=0,Maximum=100};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button start=new(){Content="Download for review",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button cancel=new(){Content="Cancel",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,0),IsEnabled=false};
    private readonly Button close=new(){Content="Close",Padding=new Thickness(10,5,10,5),IsCancel=true};
    private readonly StackPanel fields=new();
    private CancellationTokenSource? cts;
    private bool verifying;
    public FirmwareDownloadWindow(FirmwareCatalogReport catalog)
    {
        this.catalog=catalog;
        Title="Download Lenovo BIOS package for review";
        Width=760;Height=640;MinWidth=520;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        fields.Children.Add(new TextBlock{Text="Download BIOS package",FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
        fields.Children.Add(new TextBlock{Text=$"Machine type {catalog.MachineType} | BIOS {catalog.InstalledBios}",FontWeight=FontWeights.SemiBold});
        fields.Children.Add(new TextBlock{Text="Select a package and enter its SHA-256 from an independently trusted source. The catalog is refreshed before download. No installer will be executed. Check the vendor's compatibility and release notes.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)});
        fields.Children.Add(new TextBlock{Text="Catalog package"});
        foreach(var item in catalog.Candidates)
            packages.Items.Add(new ComboBoxItem{Content=$"{item.Id} | {item.Version} | {item.Comparison}",Tag=item});
        fields.Children.Add(packages);
        fields.Children.Add(new TextBlock{Text="Expected SHA-256"});fields.Children.Add(hash);
        fields.Children.Add(new TextBlock{Text="Destination parent"});
        var row=new DockPanel();
        var browse=new Button{Content="Browse...",Margin=new Thickness(8,4,0,8),Padding=new Thickness(8,3,8,3)};
        DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(destination);
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Choose a local NTFS folder"};if(picker.ShowDialog(this)==true)destination.Text=picker.FolderName;};
        fields.Children.Add(row);
        var formScroll=DialogLayout.TopForm(this,fields);
        DockPanel.SetDock(formScroll,Dock.Top);root.Children.Add(formScroll);
        var footer=new StackPanel{Margin=new Thickness(0,8,0,0)};
        footer.Children.Add(status);footer.Children.Add(bar);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{start,cancel,close})buttons.Children.Add(b);
        footer.Children.Add(buttons);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(report);Content=root;
        packages.SelectionChanged+=(_,_)=>{hash.Clear();Update();};
        hash.TextChanged+=(_,_)=>Update();
        destination.TextChanged+=(_,_)=>Update();
        start.Click+=async(_,_)=>await RunAsync();
        cancel.Click+=(_,_)=>{if(!verifying){cts?.Cancel();cancel.IsEnabled=false;status.Text="Cancelling...";}};
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(cts is not null)e.Cancel=true;};
        if(packages.Items.Count>0)packages.SelectedIndex=0;
        Update();
    }
    private void Update()
    {
        bool idle=cts is null;
        start.IsEnabled=idle&&packages.SelectedItem is ComboBoxItem&&WimReadiness.IsSha256(hash.Text.Trim())&&
            !string.IsNullOrWhiteSpace(destination.Text);
        fields.IsEnabled=close.IsEnabled=idle;cancel.IsEnabled=!idle&&!verifying&&cts?.IsCancellationRequested==false;
    }
    private async Task RunAsync()
    {
        if(cts is not null||packages.SelectedItem is not ComboBoxItem item||item.Tag is not FirmwareCandidate selected)return;
        string digest=hash.Text.Trim(),parent=destination.Text.Trim();
        if(!WimReadiness.IsSha256(digest))return;
        using var source=new CancellationTokenSource();
        cts=source;verifying=false;Update();report.Clear();bar.Value=0;bar.IsIndeterminate=true;status.Text="Refreshing catalog...";
        var progress=new Progress<TransferProgress>(p=>{
            if(!ReferenceEquals(cts,source))return;
            verifying=p.Stage.StartsWith("Checking Authenticode",StringComparison.Ordinal);
            bar.IsIndeterminate=p.TotalBytes==0;
            if(p.TotalBytes>0)bar.Value=p.Percent;
            status.Text=p.TotalBytes>0?$"{p.Stage}: {p.Percent:F1}% ({p.Bytes/1048576.0:F1}/{p.TotalBytes/1048576.0:F1} MiB)":p.Stage;
            Update();
        });
        try
        {
            var result=await Task.Run(()=>FirmwarePackageDownload.DownloadAsync(selected.Id,digest,parent,catalog,progress,source.Token));
            report.Text=JsonSerializer.Serialize(result,Codec.Json);
            status.Text=result.Status+": "+result.Message;
            if(result.Status=="DownloadedForReview")bar.Value=100;
        }
        catch(Exception ex){status.Text="Download unavailable: "+ex.Message;}
        finally{cts=null;verifying=false;bar.IsIndeterminate=false;Update();}
    }
}
