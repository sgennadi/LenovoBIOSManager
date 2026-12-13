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

internal sealed record ApplicationUpdateActions(
    Func<string,string,CancellationToken,Task<ApplicationUpdateReport>> Check,
    Func<ApplicationRelease,string,string,string,string,IProgress<TransferProgress>,CancellationToken,Task<ApplicationPreparedVersion>> Prepare,
    Func<string,string,string,string,CancellationToken,ApplicationPackageReport> VerifyInstalled,
    Func<bool> Elevated,
    Func<Window,string,bool> Confirm,
    Func<string,string,CancellationToken,Task<ApplicationStartupResult>> Start)
{
    internal static ApplicationUpdateActions Native()=>new(ApplicationUpdates.CheckAsync,
        (release,current,channel,pin,parent,progress,token)=>ApplicationUpdatePreparation.PrepareAsync(release,current,channel,pin,parent,progress,token),
        ApplicationPackageStage.VerifyInstalled,WmiProvider.IsAdministrator,
        (owner,version)=>MessageBox.Show(owner,"Open verified version "+version+" and close the current session? "+
            "Existing tasks and settings are not rolled back.","Switch application version",MessageBoxButton.YesNo,
            MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes,
        ApplicationStartupMonitor.StartAsync);
}

internal sealed class ApplicationUpdateWindow:Window
{
    private readonly ComboBox channel=new(){ItemsSource=new[]{"stable","preview"},SelectedIndex=0,MinWidth=110};
    private readonly Button check=new(){Content="Check for updates",Padding=new Thickness(10,5,10,5)},
        cancel=new(){Content="Cancel",Padding=new Thickness(10,5,10,5)},
        open=new(){Content="Open release page",Padding=new Thickness(10,5,10,5)},
        close=new(){Content="Close",Padding=new Thickness(10,5,10,5)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly TextBox details=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly string version;
    private readonly ApplicationUpdateActions actions;
    private CancellationTokenSource? active;private ApplicationUpdateReport? result;
    private ApplicationPreparedVersion? prepared;
    private bool switchAttempted,starting,changing;
    private readonly TextBlock releaseInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5)},
        guidedReason=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5)};
    private readonly TextBox approvedPin=new(){MaxLength=64},installParent=new();
    private readonly ProgressBar progress=new(){Height=7,Minimum=0,Maximum=100};
    private readonly Button pickInstallParent=new(){Content="Browse..."},
        prepareUpdate=new(){Content="Download and prepare",Padding=new Thickness(10,5,10,5)},
        restart=new(){Content="Open prepared version",Padding=new Thickness(10,5,10,5)};
    public bool VersionStarted{get;private set;}
    public bool LaunchAttempted=>switchAttempted;
    private readonly bool allowSwitch;
    private readonly TextBox zipPath=new(),targetVersion=new(){MaxLength=64},digest=new(){MaxLength=64},parent=new();
    private readonly Button pickZip=new(){Content="Browse..."},pickParent=new(){Content="Browse..."},
        inspect=new(){Content="Verify ZIP"},stage=new(){Content="Stage new version"},
        switchVersion=new(){Content="Open verified version"};
    public ApplicationUpdateWindow(bool allowSwitch,bool autoCheck=false):this(allowSwitch,autoCheck,
        ApplicationUpdates.CurrentVersion(Assembly.GetExecutingAssembly()),ApplicationUpdateActions.Native()){}
    internal ApplicationUpdateWindow(bool allowSwitch,bool autoCheck,string version,ApplicationUpdateActions actions)
    {
        this.allowSwitch=allowSwitch;this.version=version;this.actions=actions;
        channel.SelectedItem=version.Contains('-')?"preview":"stable";
        installParent.Text=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Title="Application Updates";Width=860;Height=730;MinWidth=560;MinHeight=460;UseLayoutRounding=true;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=13;
        var root=new DockPanel{Margin=new Thickness(14)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="Application Updates",FontSize=24,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="Installed version: "+version,Margin=new Thickness(0,5,0,5)});
        header.Children.Add(new TextBlock{Text="Download and prepare a verified new application version without replacing this installation. Opening a new version requires confirmation and observed main-window readiness. No BIOS update.",TextWrapping=TextWrapping.Wrap});
        var choices=new WrapPanel{Margin=new Thickness(0,8,0,8)};
        choices.Children.Add(new TextBlock{Text="Channel: ",VerticalAlignment=VerticalAlignment.Center});
        choices.Children.Add(channel);header.Children.Add(choices);
        header.Children.Add(releaseInfo);
        header.Children.Add(Field("Independently approved release ZIP SHA-256",approvedPin));
        header.Children.Add(Field("Existing protected NTFS parent",installParent,pickInstallParent));
        header.Children.Add(new TextBlock{Text="Published GitHub digests are metadata, not independent approval. Verify the release and obtain the approved archive digest separately.",TextWrapping=TextWrapping.Wrap});
        var guided=new WrapPanel{Margin=new Thickness(0,6,0,3)};
        prepareUpdate.Margin=new Thickness(0,0,6,4);restart.Margin=new Thickness(0,0,6,4);
        UiBrand.IconButton(prepareUpdate,"\uE896");UiBrand.IconButton(restart,"\uE768");
        guided.Children.Add(prepareUpdate);guided.Children.Add(restart);header.Children.Add(guided);
        header.Children.Add(guidedReason);
        var fields=new StackPanel();
        fields.Children.Add(new TextBlock{Text="Use a separately obtained and independently approved ZIP. Older versions may be opened only from an already verified version directory.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)});
        fields.Children.Add(Field("Release ZIP",zipPath,pickZip));
        fields.Children.Add(Field("Version (e.g. 0.1.0-preview.2)",targetVersion));
        fields.Children.Add(Field("Independently approved archive SHA-256",digest));
        fields.Children.Add(Field("Existing protected NTFS parent",parent,pickParent));
        var packageButtons=new WrapPanel();foreach(var b in new[]{inspect,stage,switchVersion}){b.Margin=new Thickness(0,0,6,4);b.Padding=new Thickness(8,4,8,4);packageButtons.Children.Add(b);}
        fields.Children.Add(packageButtons);
        header.Children.Add(new Expander{Header="Advanced / manual ZIP and rollback",Content=fields,IsExpanded=false});
        var form=DialogLayout.TopForm(this,header,460);DockPanel.SetDock(form,Dock.Top);root.Children.Add(form);
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(progress);
        var footerActions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var b in new[]{check,cancel,open,close}){b.Margin=new Thickness(4);footerActions.Children.Add(b);}
        footer.Children.Add(footerActions);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(details);Content=root;
        SetId(channel,"ApplicationUpdateChannel");SetId(check,"ApplicationUpdateCheck");
        SetId(approvedPin,"ApplicationUpdatePin");SetId(installParent,"ApplicationUpdateParent");
        SetId(prepareUpdate,"ApplicationUpdatePrepare");SetId(restart,"ApplicationUpdateRestart");
        SetId(releaseInfo,"ApplicationUpdateRelease");SetId(guidedReason,"ApplicationUpdateReason");SetId(status,"ApplicationUpdateStatus");
        check.Click+=async(_,_)=>await CheckAsync();cancel.Click+=(_,_)=>{if(!starting)active?.Cancel();Update();};
        close.Click+=(_,_)=>Close();
        channel.SelectionChanged+=(_,_)=>{
            result=null;prepared=null;approvedPin.Clear();releaseInfo.Text="";details.Clear();status.Text="Choose Check for updates.";Update();
        };
        foreach(var input in new[]{approvedPin,installParent})
            input.TextChanged+=(_,_)=>{if(!changing){prepared=null;Update();}};
        pickInstallParent.Click+=(_,_)=>{
            var picker=new OpenFolderDialog{Title="Existing administrator-controlled local NTFS parent"};
            if(picker.ShowDialog(this)==true)installParent.Text=picker.FolderName;
        };
        prepareUpdate.Click+=async(_,_)=>await PrepareUpdateAsync();
        restart.Click+=async(_,_)=>await OpenPreparedAsync();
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
        if(autoCheck)
        {
            bool loaded=false;
            Loaded+=async(_,_)=>{if(loaded)return;loaded=true;await CheckAsync();};
        }
    }
    private static void SetId(DependencyObject element,string id)=>System.Windows.Automation.AutomationProperties.SetAutomationId(element,id);
    private string? PrepareReason()
    {
        if(!allowSwitch)return "Version switching disabled in this application session (prior BIOS write or version launch attempt).";
        if(switchAttempted)return "A version launch was attempted. Inspect the outcome before another switch.";
        if(result?.Status!="UpdateAvailable"||result.Release is not ApplicationRelease release)
            return "Check for a newer supported release.";
        if(release.AssetUrl is null)return "The release has no supported Windows x64 ZIP.";
        if(!WimReadiness.IsSha256(approvedPin.Text.Trim()))return "Enter the independently approved archive SHA-256.";
        try{_=ApplicationAssetDownload.Source(release,version,approvedPin.Text.Trim());}
        catch(Exception){return "The release identity or published SHA-256 conflicts with the approved archive.";}
        if(!actions.Elevated())return "Run as administrator to prepare a protected version directory.";
        if(string.IsNullOrWhiteSpace(installParent.Text))return "Choose an existing protected local NTFS parent.";
        return null;
    }
    private bool PreparedMatches()
    {
        var release=result?.Release;
        var p=prepared;
        return release is not null&&p is not null&&p.Installed.Status=="VerifiedInstalledVersion"&&
            p.Installed.Version==release.Version&&p.Installed.PackageSha256.Equals(approvedPin.Text.Trim(),StringComparison.OrdinalIgnoreCase)&&
            !string.IsNullOrWhiteSpace(p.Installed.Directory)&&!string.IsNullOrWhiteSpace(p.ZipPath)&&
            string.Equals(p.Parent,installParent.Text.Trim(),StringComparison.OrdinalIgnoreCase);
    }
    private void Update()
    {
        bool idle=active is null,editable=idle&&!switchAttempted;
        check.IsEnabled=channel.IsEnabled=editable;close.IsEnabled=idle;
        cancel.IsEnabled=active is not null&&!starting&&!active.IsCancellationRequested;
        open.IsEnabled=idle&&result?.Release is not null;
        zipPath.IsEnabled=targetVersion.IsEnabled=digest.IsEnabled=parent.IsEnabled=pickZip.IsEnabled=pickParent.IsEnabled=editable;
        approvedPin.IsEnabled=installParent.IsEnabled=pickInstallParent.IsEnabled=editable;
        bool valid=editable&&zipPath.Text.Trim().Length>0&&ApplicationUpdates.ValidVersion(targetVersion.Text.Trim())&&WimReadiness.IsSha256(digest.Text.Trim());
        inspect.IsEnabled=valid;
        stage.IsEnabled=valid&&parent.Text.Trim().Length>0&&ApplicationUpdates.IsNewer(targetVersion.Text.Trim(),version)&&actions.Elevated();
        switchVersion.IsEnabled=valid&&allowSwitch&&parent.Text.Trim().Length>0&&targetVersion.Text.Trim()!=version;
        switchVersion.ToolTip=allowSwitch?"Verify the selected installed version, then open it and close this session.":"Version switching disabled in this application session (prior BIOS write or version launch attempt).";
        string? reason=PrepareReason();
        bool ready=reason is null&&PreparedMatches();
        prepareUpdate.IsEnabled=editable&&reason is null&&!ready;
        restart.IsEnabled=editable&&ready;
        guidedReason.Text=!idle?"Operation in progress. The current installation is unchanged.":
            reason??(ready?"New version verified. Open it when ready; the current installation and pinned ZIP are retained.":
                "Download, verify and stage in a separate version directory. No automatic launch.");
    }
    private async Task PrepareUpdateAsync()
    {
        if(!prepareUpdate.IsEnabled||active is not null||PrepareReason() is not null||result?.Release is not ApplicationRelease release)return;
        string pin=approvedPin.Text.Trim(),root=installParent.Text.Trim(),selectedChannel=(string)channel.SelectedItem;
        prepared=null;using var cts=new CancellationTokenSource();active=cts;progress.Value=0;progress.IsIndeterminate=true;
        status.Text="Preparing the selected application update...";Update();
        var observer=new Progress<TransferProgress>(p=>{
            if(!ReferenceEquals(active,cts)||cts.IsCancellationRequested)return;
            progress.IsIndeterminate=p.TotalBytes==0;
            if(p.TotalBytes>0)progress.Value=p.Percent;
            status.Text=p.TotalBytes>0?$"{p.Stage}: {p.Percent:F1}%":p.Stage;
        });
        try
        {
            var p=await Task.Run(()=>actions.Prepare(release,version,selectedChannel,pin,root,observer,cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            // Native preparation returns a canonical parent. Reflect that exact
            // path, but never turn a downloaded digest into approval.
            changing=true;
            try{installParent.Text=p.Parent;}finally{changing=false;}
            prepared=p;
            if(!PreparedMatches()){prepared=null;throw new InvalidDataException("Prepared version does not match the selected approved release.");}
            details.Text=JsonSerializer.Serialize(p,Codec.Json);
            progress.Value=100;status.Text="Verified version prepared. No application launched.";
        }
        catch(OperationCanceledException){prepared=null;status.Text="Preparation cancelled. Existing versions unchanged; incomplete files are not executable updates.";}
        catch(Exception ex){prepared=null;status.Text="Preparation unavailable: "+ex.Message;}
        finally{active=null;progress.IsIndeterminate=false;Update();}
    }
    private async Task OpenPreparedAsync()
    {
        if(!restart.IsEnabled||active is not null||PrepareReason() is not null||!PreparedMatches())return;
        var p=prepared!;var selected=result!.Release!.Version;string pin=approvedPin.Text.Trim();
        if(!actions.Confirm(this,selected)||!PreparedMatches()||PrepareReason() is not null)return;
        using var cts=new CancellationTokenSource();active=cts;starting=true;Update();progress.IsIndeterminate=true;
        status.Text="Rechecking every installed file before opening the verified version...";
        try
        {
            var verified=await Task.Run(()=>actions.VerifyInstalled(p.ZipPath,selected,pin,p.Parent,cts.Token));
            if(verified.Status!="VerifiedInstalledVersion"||verified.Version!=selected||
                !verified.PackageSha256.Equals(pin,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(verified.Directory,p.Installed.Directory,StringComparison.OrdinalIgnoreCase)||
                string.IsNullOrWhiteSpace(verified.Directory))
                throw new InvalidDataException("Prepared version changed since review.");
            string executable=Path.Combine(verified.Directory,"GUI","LenovoBIOSManager.exe");
            await StartVerifiedAsync(executable,selected,cts.Token);
        }
        catch(Exception ex){prepared=null;status.Text=switchAttempted?
            "Version launch outcome unavailable. Current version retained; inspect the new process before another BIOS operation. "+ex.GetType().Name:
            "Version verification failed: "+ex.Message;}
        finally{active=null;starting=false;progress.IsIndeterminate=false;Update();}
        if(VersionStarted)Close();
    }
    private async Task StartVerifiedAsync(string executable,string selected,CancellationToken token)
    {
        switchAttempted=true;
        status.Text="Waiting for the verified version's responsive main window...";
        var startup=await actions.Start(executable,selected,token);
        details.Text=JsonSerializer.Serialize(startup,Codec.Json);
        VersionStarted=startup.Ready;
        status.Text=startup.Ready?"Verified version started and main window observed.":
            startup.Status+": "+startup.Message+" No automatic retry or rollback.";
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
        if(active is not null||switchAttempted||mode=="stage"&&!stage.IsEnabled||mode=="switch"&&!switchVersion.IsEnabled||mode=="inspect"&&!inspect.IsEnabled)return;
        string zip=zipPath.Text.Trim(),selected=targetVersion.Text.Trim(),pin=digest.Text.Trim(),root=parent.Text.Trim();
        if(mode=="switch"&&MessageBox.Show(this,"Open verified version "+selected+" and close the current session? "+
            "An older version may lack security fixes. Existing tasks and settings are not rolled back.",
            "Switch application version",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        using var cts=new CancellationTokenSource();active=cts;starting=mode=="switch";Update();status.Text="Verifying approved application package...";
        try
        {
            var report=await Task.Run(()=>{
                if(mode=="stage")return ApplicationPackageStage.Stage(zip,selected,version,pin,root,cts.Token);
                if(mode=="switch")return actions.VerifyInstalled(zip,selected,pin,root,cts.Token);
                using var input=new FileStream(zip,FileMode.Open,FileAccess.Read,FileShare.Read);
                return ApplicationPackage.Inspect(input,selected,pin,token:cts.Token);
            });
            cts.Token.ThrowIfCancellationRequested();
            details.Text=JsonSerializer.Serialize(report,Codec.Json);
            if(mode=="switch")
            {
                if(report.Status!="VerifiedInstalledVersion"||report.Version!=selected||
                    !report.PackageSha256.Equals(pin,StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(report.Directory))
                    throw new InvalidDataException("Installed version does not match the reviewed package.");
                string executable=Path.Combine(report.Directory,"GUI","LenovoBIOSManager.exe");
                // Older versions also require startup observation before handoff.
                await StartVerifiedAsync(executable,selected,cts.Token);
            }
            else status.Text=report.Status;
        }
        catch(OperationCanceledException){status.Text="Cancelled.";}
        catch(Exception ex){status.Text=switchAttempted?
            "Version launch outcome unavailable. Current version retained; inspect the new process. "+ex.GetType().Name:
            "Package operation unavailable: "+ex.Message;}
        finally{active=null;starting=false;Update();}
        if(VersionStarted)Close();
    }

    private async Task CheckAsync()
    {
        if(active is not null||switchAttempted)return;
        result=null;prepared=null;approvedPin.Clear();releaseInfo.Text="";
        using var cts=new CancellationTokenSource();active=cts;details.Clear();Update();status.Text="Checking GitHub releases...";progress.IsIndeterminate=true;
        try
        {
            var observed=await actions.Check(version,(string)channel.SelectedItem,cts.Token);
            cts.Token.ThrowIfCancellationRequested();result=observed;
            details.Text=JsonSerializer.Serialize(result,Codec.Json);status.Text=result.Message;
            if(result.Release is { } release)
            {
                targetVersion.Text=release.Version;
                releaseInfo.Text=$"Available: {release.Version} | {(release.Preview?"Preview":"Stable")} | "+
                    (release.AssetBytes is long bytes?$"{bytes/1048576.0:F1} MiB":"No supported ZIP")+
                    "\nPublished SHA-256 (metadata only): "+(release.PublishedSha256??"Not supplied");
            }
            else releaseInfo.Text=result.Status;
        }
        catch(OperationCanceledException){status.Text="Check cancelled.";}
        catch(Exception ex){status.Text="Check failed: "+ex.Message;}
        finally{active=null;progress.IsIndeterminate=false;Update();}
    }
}
