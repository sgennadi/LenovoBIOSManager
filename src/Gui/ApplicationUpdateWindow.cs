using System.Text.Json;
using System.IO;
using Microsoft.Win32;
using LenovoBiosManager.Windows;
using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Reflection;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class ApplicationUpdateWindow:Window
{
    private readonly ComboBox channel=new(){ItemsSource=new[]{"stable","preview"},SelectedIndex=0,MinWidth=110};
    private readonly Button check=new(){Content="Check for updates",Padding=new Thickness(10,5,10,5)},
        cancel=new(){Content="Cancel",Padding=new Thickness(10,5,10,5)},
        open=new(){Content="Open release page",Padding=new Thickness(10,5,10,5)},
        close=new(){Content="Close",Padding=new Thickness(10,5,10,5)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly TextBox details=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly string version=ApplicationUpdates.CurrentVersion(Assembly.GetExecutingAssembly());
    private CancellationTokenSource? active;private ApplicationUpdateReport? result;
    public bool VersionStarted{get;private set;}
    private readonly bool allowSwitch;
    private readonly TextBox zipPath=new(),targetVersion=new(){MaxLength=64},digest=new(){MaxLength=64},parent=new();
    private readonly Button pickZip=new(){Content="Browse..."},pickParent=new(){Content="Browse..."},
        inspect=new(){Content="Verify ZIP"},stage=new(){Content="Stage new version"},
        switchVersion=new(){Content="Open verified version"};
    public ApplicationUpdateWindow(bool allowSwitch)
    {
        this.allowSwitch=allowSwitch;
        Title="Application Updates";Width=820;Height=700;MinWidth=560;MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=13;
        var root=new DockPanel{Margin=new Thickness(14)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="Application Updates",FontSize=24,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Installed version: "+version,Margin=new Thickness(0,5,0,5)});
        header.Children.Add(new TextBlock{Text="Check the official project GitHub repository. No automatic installation or BIOS update.",TextWrapping=TextWrapping.Wrap});
        var choices=new WrapPanel{Margin=new Thickness(0,8,0,8)};
        choices.Children.Add(new TextBlock{Text="Channel: ",VerticalAlignment=VerticalAlignment.Center});
        choices.Children.Add(channel);header.Children.Add(choices);
        var fields=new StackPanel();
        fields.Children.Add(new TextBlock{Text="Use a separately obtained and independently approved ZIP. Older versions may be opened only from an already verified version directory.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)});
        fields.Children.Add(Field("Release ZIP",zipPath,pickZip));
        fields.Children.Add(Field("Version (e.g. 0.1.0-preview.2)",targetVersion));
        fields.Children.Add(Field("Independently approved archive SHA-256",digest));
        fields.Children.Add(Field("Existing protected NTFS parent",parent,pickParent));
        var packageButtons=new WrapPanel();foreach(var b in new[]{inspect,stage,switchVersion}){b.Margin=new Thickness(0,0,6,4);b.Padding=new Thickness(8,4,8,4);packageButtons.Children.Add(b);}
        fields.Children.Add(packageButtons);
        header.Children.Add(new Expander{Header="Package / version management",Content=fields,IsExpanded=false});
        var form=DialogLayout.TopForm(this,header,380);DockPanel.SetDock(form,Dock.Top);root.Children.Add(form);
        var footer=new StackPanel();footer.Children.Add(status);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var b in new[]{check,cancel,open,close}){b.Margin=new Thickness(4);actions.Children.Add(b);}
        footer.Children.Add(actions);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(details);Content=root;
        check.Click+=async(_,_)=>await CheckAsync();cancel.Click+=(_,_)=>{active?.Cancel();Update();};
        close.Click+=(_,_)=>Close();channel.SelectionChanged+=(_,_)=>{result=null;details.Clear();status.Text="Choose Check for updates.";Update();};
        open.Click+=(_,_)=>{
            if(result?.Release is not { } release)return;
            try{Process.Start(new ProcessStartInfo(release.ReleaseUrl){UseShellExecute=true});}
            catch(Exception ex){status.Text="Browser unavailable: "+ex.GetType().Name;}
        };
        pickZip.Click+=(_,_)=>{var picker=new OpenFileDialog{Filter="Application ZIP (*.zip)|*.zip",CheckFileExists=true};
            if(picker.ShowDialog(this)==true)zipPath.Text=picker.FileName;};
        pickParent.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Existing protected local NTFS parent"};
            if(picker.ShowDialog(this)==true)parent.Text=picker.FolderName;};
        foreach(var input in new[]{zipPath,targetVersion,digest,parent})input.TextChanged+=(_,_)=>Update();
        inspect.Click+=async(_,_)=>await PackageAsync("inspect");
        stage.Click+=async(_,_)=>await PackageAsync("stage");
        switchVersion.Click+=async(_,_)=>await PackageAsync("switch");
        Closing+=(_,e)=>{if(active is not null)e.Cancel=true;};status.Text="Choose Check for updates.";Update();
    }
    private void Update()
    {
        bool idle=active is null;
        check.IsEnabled=channel.IsEnabled=close.IsEnabled=idle;
        cancel.IsEnabled=active is not null&&!active.IsCancellationRequested;
        open.IsEnabled=idle&&result?.Release is not null;
        zipPath.IsEnabled=targetVersion.IsEnabled=digest.IsEnabled=parent.IsEnabled=pickZip.IsEnabled=pickParent.IsEnabled=idle;
        bool valid=idle&&zipPath.Text.Trim().Length>0&&ApplicationUpdates.ValidVersion(targetVersion.Text.Trim())&&WimReadiness.IsSha256(digest.Text.Trim());
        inspect.IsEnabled=valid;
        stage.IsEnabled=valid&&parent.Text.Trim().Length>0&&ApplicationUpdates.IsNewer(targetVersion.Text.Trim(),version)&&WmiProvider.IsAdministrator();
        switchVersion.IsEnabled=valid&&allowSwitch&&parent.Text.Trim().Length>0&&targetVersion.Text.Trim()!=version;
        switchVersion.ToolTip=allowSwitch?"Verify the selected installed version, then open it and close this session.":"Switching disabled after a BIOS write attempt.";
    }
    private static FrameworkElement Field(string title,TextBox box,Button? browse=null)
    {
        var panel=new StackPanel{Margin=new Thickness(0,0,0,5)};
        panel.Children.Add(new TextBlock{Text=title});
        var row=new DockPanel();if(browse is not null){DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);}
        row.Children.Add(box);panel.Children.Add(row);return panel;
    }

    private async Task PackageAsync(string mode)
    {
        if(active is not null||mode=="stage"&&!stage.IsEnabled||mode=="switch"&&!switchVersion.IsEnabled||mode=="inspect"&&!inspect.IsEnabled)return;
        string zip=zipPath.Text.Trim(),selected=targetVersion.Text.Trim(),pin=digest.Text.Trim(),root=parent.Text.Trim();
        if(mode=="switch"&&MessageBox.Show(this,"Open verified version "+selected+" and close the current session? "+
            "An older version may lack security fixes. Existing tasks and settings are not rolled back.",
            "Switch application version",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        using var cts=new CancellationTokenSource();active=cts;Update();status.Text="Verifying approved application package...";
        try
        {
            var report=await Task.Run(()=>{
                if(mode=="stage")return ApplicationPackageStage.Stage(zip,selected,version,pin,root,cts.Token);
                if(mode=="switch")return ApplicationPackageStage.VerifyInstalled(zip,selected,pin,root,cts.Token);
                using var input=new FileStream(zip,FileMode.Open,FileAccess.Read,FileShare.Read);
                return ApplicationPackage.Inspect(input,selected,pin,token:cts.Token);
            });
            cts.Token.ThrowIfCancellationRequested();
            details.Text=JsonSerializer.Serialize(report,Codec.Json);
            if(mode=="switch")
            {
                string executable=Path.Combine(report.Directory!,"GUI","LenovoBIOSManager.exe");
                // This path is derived from the independently pinned, protected
                // installation, not from an imported arbitrary command.
                var info=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)!};
                using var started=Process.Start(info)??throw new InvalidOperationException("New application could not be started.");
                VersionStarted=true;
            }
            status.Text=report.Status;
        }
        catch(OperationCanceledException){status.Text="Cancelled.";}
        catch(Exception ex){status.Text="Package operation unavailable: "+ex.Message;}
        finally{active=null;Update();}
        if(VersionStarted)Close();
    }

    private async Task CheckAsync()
    {
        if(active is not null)return;
        using var cts=new CancellationTokenSource();active=cts;result=null;details.Clear();Update();status.Text="Checking GitHub releases...";
        try
        {
            result=await ApplicationUpdates.CheckAsync(version,(string)channel.SelectedItem,cts.Token);
            details.Text=JsonSerializer.Serialize(result,Codec.Json);status.Text=result.Message;
            if(result.Release is { } release)targetVersion.Text=release.Version;
        }
        catch(OperationCanceledException){status.Text="Check cancelled.";}
        catch(Exception ex){status.Text="Check failed: "+ex.Message;}
        finally{active=null;Update();}
    }
}
