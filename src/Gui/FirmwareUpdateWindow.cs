using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareUpdateWindow:Window
{
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,10)};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button check=new(){Content="Check Lenovo catalog",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};
    private readonly Button cancel=new(){Content="Cancel check",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0),IsEnabled=false};
    private readonly Button copy=new(){Content="Copy report",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0),IsEnabled=false};
    private readonly Button close=new(){Content="Close",Padding=new Thickness(12,6,12,6),IsCancel=true};
    private readonly Button inspect=new(){Content="Verify local EXE...",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};
    private readonly Button download=new(){Content="Download package...",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0),IsEnabled=false};
    private readonly Button preflight=new(){Content="Preflight",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};
    private readonly Button install=new(){Content="Review installer...",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,8,0)};
    private readonly bool allowLaunch;
    public bool LaunchAttempted {get;private set;}
    private FirmwareCatalogReport? catalog;
    private CancellationTokenSource? cts;
    private bool checkingSignature;
    public FirmwareUpdateWindow(bool allowLaunch)
    {
        this.allowLaunch=allowLaunch;
        Title="BIOS Firmware Update Manager — catalog discovery";
        Width=850;Height=610;MinWidth=520;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="Official Lenovo BIOS catalog",FontSize=22,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Check the machine type and Windows version against Lenovo's HTTPS catalog. Only machine type and OS version are sent in the request path; the installed BIOS version is compared locally. Candidates are not verified as applicable. Review Lenovo's release notes. Download selected packages for review. The separate installer pilot requires independently trusted pins and vendor review.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,6)});
        head.Children.Add(status);DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{check,download,inspect,preflight,install,cancel,copy,close})buttons.Children.Add(b);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);root.Children.Add(report);Content=root;
        check.Click+=async(_,_)=>await CheckAsync();
        inspect.Click+=async(_,_)=>await InspectAsync();
        preflight.Click+=async(_,_)=>await PreflightAsync();
        install.Click+=(_,_)=>{
            if(cts is not null||checkingSignature)return;
            var dialog=new FirmwareInstallerWindow(allowLaunch&&!LaunchAttempted){Owner=this};
            dialog.ShowDialog();
            if(dialog.LaunchAttempted)
            {
                LaunchAttempted=true;
                status.Text="Installer launch attempted. Close this application and verify completion before any further BIOS operation.";
                install.IsEnabled=download.IsEnabled=check.IsEnabled=false;
                Close();
            }
        };
        download.Click+=(_,_)=>{
            if(cts is not null||checkingSignature||catalog?.Status!="ReviewCandidates")return;
            new FirmwareDownloadWindow(catalog){Owner=this}.ShowDialog();
        };
        cancel.Click+=(_,_)=>{cts?.Cancel();cancel.IsEnabled=false;status.Text="Cancelling...";};
        copy.Click+=(_,_)=>{try{if(report.Text.Length>0)Clipboard.SetText(report.Text);}catch(Exception ex){status.Text=ex.Message;}};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(checkingSignature)e.Cancel=true;else if(cts is not null){cts.Cancel();e.Cancel=true;}};
    }
    private async Task PreflightAsync()
    {
        if(cts is not null||checkingSignature)return;
        checkingSignature=true;install.IsEnabled=preflight.IsEnabled=download.IsEnabled=inspect.IsEnabled=check.IsEnabled=copy.IsEnabled=close.IsEnabled=false;
        report.Clear();status.Text="Inspecting power, encryption, reboot indicators and boot state...";
        try
        {
            var result=await Task.Run(FirmwarePreflight.Inspect);
            report.Text=JsonSerializer.Serialize(result,Codec.Json);
            status.Text=result.Status+". Read-only diagnostics; no flash authorization.";
        }
        catch(Exception ex){status.Text="Preflight unavailable: "+ex.Message;}
        finally
        {
            checkingSignature=false;install.IsEnabled=preflight.IsEnabled=inspect.IsEnabled=check.IsEnabled=close.IsEnabled=true;
            copy.IsEnabled=report.Text.Length>0;download.IsEnabled=catalog?.Status=="ReviewCandidates";
        }
    }
    private async Task InspectAsync()
    {
        if(cts is not null||checkingSignature)return;
        var picker=new OpenFileDialog{Title="Select BIOS package",Filter="Executable (*.exe)|*.exe",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        checkingSignature=true;install.IsEnabled=preflight.IsEnabled=download.IsEnabled=inspect.IsEnabled=check.IsEnabled=copy.IsEnabled=close.IsEnabled=false;
        report.Clear();status.Text="Checking SHA-256 and Windows Authenticode trust...";
        try
        {
            var result=await Task.Run(()=>FirmwareSignature.Inspect(picker.FileName));
            report.Text=JsonSerializer.Serialize(result,Codec.Json);
            status.Text=result.Status+": "+result.Message;
        }
        catch(Exception ex){status.Text="Verification unavailable: "+ex.Message;}
        finally{checkingSignature=false;install.IsEnabled=preflight.IsEnabled=inspect.IsEnabled=check.IsEnabled=close.IsEnabled=true;copy.IsEnabled=report.Text.Length>0;download.IsEnabled=catalog?.Status=="ReviewCandidates";}
    }
    private async Task CheckAsync()
    {
        if(cts is not null)return;
        using var source=new CancellationTokenSource();
        cts=source;catalog=null;install.IsEnabled=preflight.IsEnabled=download.IsEnabled=inspect.IsEnabled=check.IsEnabled=copy.IsEnabled=close.IsEnabled=false;cancel.IsEnabled=true;
        status.Text="Reading local hardware and checking Lenovo catalog...";report.Clear();
        try
        {
            var result=await Task.Run(()=>FirmwareUpdates.CheckLocalAsync(source.Token));
            catalog=result;
            report.Text=JsonSerializer.Serialize(result,Codec.Json);
            status.Text=$"{result.Status} | {result.MachineType} | BIOS {result.InstalledBios} | {result.Candidates.Length} candidate(s). Review required; no firmware changed.";
        }
        catch(OperationCanceledException){status.Text="Check cancelled.";}
        catch(Exception ex){status.Text=$"{ex.GetType().Name}: {ex.Message}";}
        finally{cts=null;install.IsEnabled=preflight.IsEnabled=inspect.IsEnabled=check.IsEnabled=close.IsEnabled=true;cancel.IsEnabled=false;copy.IsEnabled=report.Text.Length>0;download.IsEnabled=catalog?.Status=="ReviewCandidates";}
    }
}
