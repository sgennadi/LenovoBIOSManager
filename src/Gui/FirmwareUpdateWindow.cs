using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

// Only the existing reviewed services perform network, trust and installer
// work. Tests inject read-only fixtures; no alternate write path is added.
internal sealed record FirmwareUpdateActions(
    Func<CancellationToken,Task<FirmwareCatalogReport>> Catalog,
    Func<FirmwareReadinessReport> Preflight,
    Func<string,string,string,FirmwareCatalogReport,IProgress<TransferProgress>,CancellationToken,Task<FirmwareDownloadResult>> Download,
    Func<string,string,string,FirmwareInstallReport> Inspect,
    Func<string,string,string,FirmwareInstallReport,FirmwareInstallReport> Launch,
    Func<bool> Elevated,
    Func<Window,bool> Confirm)
{
    internal static FirmwareUpdateActions Native()=>new(
        FirmwareUpdates.CheckLocalAsync,FirmwarePreflight.Inspect,
        (id,hash,parent,catalog,progress,token)=>FirmwarePackageDownload.DownloadAsync(id,hash,parent,catalog,progress,token),
        FirmwareInstaller.Inspect,FirmwareInstaller.Launch,WmiProvider.IsAdministrator,
        owner=>MessageBox.Show(owner,"Start the reviewed Lenovo installer now? It may flash or restart Windows. Save your work, ensure stable power and follow the exact vendor instructions. No forced options or automatic retries.",
            "Confirm firmware installer",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes);
}

internal sealed class FirmwareUpdateWindow:Window
{
    private readonly bool allowLaunch;
    private readonly FirmwareUpdateActions actions;
    private readonly TextBlock identity=new(){Text="Local computer not checked.",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap},
        status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)},
        reason=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,4)};
    private readonly ComboBox packages=new(){MinHeight=28};
    private readonly TextBox fileHash=new(){MaxLength=64},signerHash=new(){MaxLength=64},parent=new();
    private readonly CheckBox reviewed=new(){Content=new TextBlock{Text="I independently verified the official Lenovo publisher, exact model, release notes, update ordering and prerequisites.",TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,7,0,3)};
    private readonly DataGrid checks=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,MaxHeight=150,
        EnableRowVirtualization=true,EnableColumnVirtualization=true};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=160};
    private readonly ProgressBar progress=new(){Height=7,Minimum=0,Maximum=100};
    private readonly Button check=Btn("Check BIOS update"),notes=Btn("Release notes"),browse=Btn("Browse..."),
        prepare=Btn("Download and verify"),launch=Btn("Start Lenovo installer"),cancel=Btn("Cancel"),close=Btn("Close"),
        manualDownload=Btn("Download for review..."),manualInspect=Btn("Verify local EXE..."),manualPreflight=Btn("Preflight only"),
        manualInstall=Btn("Review existing package..."),copy=Btn("Copy report");
    private FirmwareCatalogReport? catalog;
    private FirmwareReadinessReport? readiness;
    private FirmwareDownloadResult? downloaded;
    private FirmwareInstallReport? approved;
    private CancellationTokenSource? operation;
    private bool launchRunning,initializing;
    public bool LaunchAttempted{get;private set;}

    public FirmwareUpdateWindow(bool allowLaunch):this(allowLaunch,FirmwareUpdateActions.Native()){}
    internal FirmwareUpdateWindow(bool allowLaunch,FirmwareUpdateActions actions)
    {
        this.allowLaunch=allowLaunch;this.actions=actions;
        Title="Smart BIOS Update — local computer";
        Width=930;Height=740;MinWidth=540;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;
        var root=new DockPanel{Margin=new Thickness(14)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="Smart BIOS Update",FontSize=23,FontWeight=FontWeights.SemiBold});
        header.Children.Add(identity);header.Children.Add(new TextBlock{Text="Check local hardware and the official catalog, review prerequisites, then prepare the exact package. No automatic flash.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5)});
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var footer=new StackPanel();
        footer.Children.Add(reason);footer.Children.Add(status);footer.Children.Add(progress);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,5,0,0)};
        foreach(var b in new[]{check,prepare,launch,cancel,close})buttons.Children.Add(b);
        footer.Children.Add(buttons);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);

        var body=new StackPanel();
        body.Children.Add(Label("1. Firmware package",packages));
        body.Children.Add(notes);
        checks.Columns.Add(new DataGridTextColumn{Header="Check",Binding=new System.Windows.Data.Binding("Name"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        checks.Columns.Add(new DataGridTextColumn{Header="Status",Binding=new System.Windows.Data.Binding("Status"),Width=new DataGridLength(.8,DataGridLengthUnitType.Star)});
        checks.Columns.Add(new DataGridTextColumn{Header="Details",Binding=new System.Windows.Data.Binding("Detail"),Width=new DataGridLength(3,DataGridLengthUnitType.Star)});
        body.Children.Add(new Expander{Header="Preflight observations",IsExpanded=true,Content=checks,Margin=new Thickness(0,3,0,7)});
        body.Children.Add(new TextBlock{Text="2. Independently approved package and signer",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,4)});
        body.Children.Add(new TextBlock{Text="Obtain both SHA-256 values independently. Do not copy the hashes from the downloaded package to approve it. Use an existing administrator-controlled local NTFS folder.",TextWrapping=TextWrapping.Wrap});
        body.Children.Add(Label("Package SHA-256",fileHash));body.Children.Add(Label("Signer certificate SHA-256",signerHash));
        var path=new DockPanel();DockPanel.SetDock(browse,Dock.Right);path.Children.Add(browse);path.Children.Add(parent);
        body.Children.Add(Label("Protected destination parent",path));
        body.Children.Add(reviewed);
        var advanced=new StackPanel();
        var tools=new WrapPanel();foreach(var b in new[]{manualDownload,manualInspect,manualPreflight,manualInstall,copy})tools.Children.Add(b);
        advanced.Children.Add(tools);
        advanced.Children.Add(report);
        body.Children.Add(new Expander{Header="Advanced / detailed report",Content=advanced,Margin=new Thickness(0,6,0,0)});
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});Content=root;

        SetId(check,"SmartFirmwareCheck");SetId(packages,"SmartFirmwarePackage");SetId(fileHash,"SmartFirmwareFileHash");
        SetId(signerHash,"SmartFirmwareSignerHash");SetId(parent,"SmartFirmwareParent");SetId(prepare,"SmartFirmwarePrepare");
        SetId(launch,"SmartFirmwareLaunch");SetId(reviewed,"SmartFirmwareReviewed");SetId(reason,"SmartFirmwareReason");
        SetId(status,"SmartFirmwareStatus");SetId(cancel,"SmartFirmwareCancel");SetId(checks,"SmartFirmwarePreflight");
        foreach(var (button,glyph) in new[]{(check,"\uE721"),(prepare,"\uE896"),(launch,"\uE768"),(notes,"\uE8A7"),(cancel,"\uE711")})
            UiBrand.IconButton(button,glyph);
        packages.SelectionChanged+=(_,_)=>{
            if(!initializing)
            {
                initializing=true;
                try{fileHash.Clear();signerHash.Clear();}
                finally{initializing=false;}
                InvalidatePreparation();
            }
            Update();
        };
        foreach(var input in new[]{fileHash,signerHash,parent})
            input.TextChanged+=(_,_)=>{if(!initializing){InvalidatePreparation();Update();}};
        reviewed.Checked+=(_,_)=>Update();reviewed.Unchecked+=(_,_)=>Update();
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Choose an administrator-controlled local NTFS folder"};
            if(picker.ShowDialog(this)==true)parent.Text=picker.FolderName;};
        check.Click+=async(_,_)=>await CheckAsync();
        prepare.Click+=async(_,_)=>await PrepareAsync();
        launch.Click+=async(_,_)=>await LaunchAsync();
        cancel.Click+=(_,_)=>{if(!launchRunning){operation?.Cancel();status.Text="Cancelling; active native trust and WMI calls must finish.";Update();}};
        close.Click+=(_,_)=>Close();
        notes.Click+=(_,_)=>OpenNotes();
        manualDownload.Click+=(_,_)=>{if(operation is null&&!LaunchAttempted&&catalog?.Status=="ReviewCandidates")
            new FirmwareDownloadWindow(catalog){Owner=this}.ShowDialog();};
        manualInspect.Click+=async(_,_)=>await InspectLocalAsync();
        manualPreflight.Click+=async(_,_)=>await PreflightOnlyAsync();
        manualInstall.Click+=(_,_)=>{
            if(operation is not null||LaunchAttempted)return;
            var dialog=new FirmwareInstallerWindow(allowLaunch){Owner=this};
            dialog.ShowDialog();
            if(dialog.LaunchAttempted){LaunchAttempted=true;InvalidatePreparation();status.Text="Installer launch attempted. Close and verify the outcome before further firmware operations.";Update();}
        };
        copy.Click+=(_,_)=>{try{if(report.Text.Length>0)Clipboard.SetText(report.Text);}catch(Exception ex){status.Text=ex.GetType().Name;}};
        Closing+=(_,e)=>{if(operation is not null){if(!launchRunning)operation.Cancel();e.Cancel=true;}};
        SizeChanged+=(_,_)=>ResizeContent();
        Loaded+=(_,_)=>ResizeContent();
        status.Text="Ready. No catalog or hardware request made.";
        Update();
    }
    private void ResizeContent()
    {
        double height=ActualHeight>0?ActualHeight:Height;
        if(!double.IsFinite(height))return;
        checks.MaxHeight=Math.Clamp(height*0.38,100,900);
        report.MaxHeight=Math.Clamp(height*0.40,120,1000);
    }
    private static Button Btn(string label)=>new(){Content=label,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private static void SetId(DependencyObject item,string id)=>System.Windows.Automation.AutomationProperties.SetAutomationId(item,id);
    private static FrameworkElement Label(string label,FrameworkElement field)
    {
        var panel=new StackPanel{Margin=new Thickness(0,4,0,5)};
        panel.Children.Add(new TextBlock{Text=label});panel.Children.Add(field);return panel;
    }
    private FirmwareCandidate? Selected=>(packages.SelectedItem as ComboBoxItem)?.Tag as FirmwareCandidate;
    private void InvalidatePreparation()
    {
        approved=null;downloaded=null;
        reviewed.IsChecked=false;
    }
    private string? PrepareReason()
    {
        if(LaunchAttempted)return "A launch was already attempted. Verify the outcome; no retry in this session.";
        if(!allowLaunch)return "A firmware operation was already attempted in the parent session. Manual review only.";
        if(catalog is null||readiness is null)return "Check BIOS update to read the local identity, catalog and preflight.";
        if(catalog.Status!="ReviewCandidates"||catalog.Warnings.Length!=0)return "A complete local Lenovo catalog is required. Review the detailed report.";
        if(Selected is not FirmwareCandidate selected)return "Select the exact firmware package. Multiple candidates are never ranked automatically.";
        if(FirmwareInstallPolicy.BlockReason(catalog,selected,catalog,readiness) is string blocked)
        {
            var bad=readiness.Checks.Where(c=>c.Name!="Vendor prerequisites"&&c.Status!="Observed")
                .Select(c=>c.Name+": "+c.Status+" — "+c.Detail);
            return blocked+" "+string.Join("; ",bad.Take(2))+(bad.Count()>2?" See Preflight observations for all checks.":"");
        }
        if(!actions.Elevated())return "Run as administrator for the reviewed local installer workflow.";
        if(!WimReadiness.IsSha256(fileHash.Text.Trim())||!WimReadiness.IsSha256(signerHash.Text.Trim()))
            return "Enter independently approved package and signer-certificate SHA-256 pins.";
        if(string.IsNullOrWhiteSpace(parent.Text))return "Choose an existing protected local NTFS destination.";
        return null;
    }
    private bool ApprovedMatches()
    {
        if(approved?.Status!="ReviewBeforeLaunch"||downloaded?.Status!="DownloadedForReview"||Selected is not FirmwareCandidate selected||
            approved.Candidate!=selected||downloaded.Candidate!=selected||approved.Signature is not {Status:"TrustedSignature",ExpectedHashMatches:true} sig||
            downloaded.Signature is not {Status:"TrustedSignature",ExpectedHashMatches:true} dlSig||
            approved.Preflight is not FirmwareReadinessReport fresh||catalog is null||
            FirmwareInstallPolicy.BlockReason(catalog,selected,catalog,fresh) is not null)
            return false;
        return !string.IsNullOrWhiteSpace(downloaded.Directory)&&!string.IsNullOrWhiteSpace(downloaded.PackagePath)&&
            string.Equals(approved.PackagePath,downloaded.PackagePath,StringComparison.OrdinalIgnoreCase)&&
            FirmwareInstallPolicy.PinsMatch(fileHash.Text.Trim(),signerHash.Text.Trim(),sig.Sha256,sig.CertificateSha256)&&
            FirmwareInstallPolicy.PinsMatch(fileHash.Text.Trim(),signerHash.Text.Trim(),dlSig.Sha256,dlSig.CertificateSha256);
    }
    private void Update()
    {
        bool idle=operation is null,editable=idle&&!LaunchAttempted;
        progress.Visibility=idle?Visibility.Collapsed:Visibility.Visible;
        check.IsEnabled=editable;
        foreach(var c in new Control[]{packages,fileHash,signerHash,parent,browse})c.IsEnabled=editable;
        notes.IsEnabled=editable&&NotesUri() is not null;
        manualDownload.IsEnabled=editable&&catalog?.Status=="ReviewCandidates"&&catalog.Warnings.Length==0;
        manualInspect.IsEnabled=manualPreflight.IsEnabled=manualInstall.IsEnabled=editable;
        copy.IsEnabled=idle&&report.Text.Length>0;
        string? blocked=PrepareReason();
        bool ready=blocked is null&&ApprovedMatches();
        prepare.IsEnabled=editable&&blocked is null&&!ready;
        reviewed.IsEnabled=editable&&ready;
        launch.IsEnabled=editable&&ready&&reviewed.IsChecked==true;
        cancel.IsEnabled=!idle&&!launchRunning&&operation?.IsCancellationRequested==false;
        close.IsEnabled=idle;
        reason.Text=!idle?"Operation in progress. No additional action until it finishes.":
            blocked??(ready?(reviewed.IsChecked==true?"Ready for explicit installer confirmation. All checks will be repeated before launch.":
                "Package reviewed. Read the official notes and explicitly acknowledge vendor prerequisites."):"Download and verify the exact package; installation remains a separate action.");
    }
    private Uri? NotesUri()
    {
        if(!Uri.TryCreate(Selected?.ReadmeUrl,UriKind.Absolute,out var uri))return null;
        string ext=Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return (ext is ".txt" or ".htm" or ".html")&&FirmwareCatalog.OfficialFile(uri,ext)?uri:null;
    }
    private void OpenNotes()
    {
        if(operation is not null||LaunchAttempted||NotesUri() is not Uri uri)return;
        try{Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}
        catch(Exception ex){status.Text="Release notes could not be opened ("+ex.GetType().Name+").";}
    }
    private CancellationTokenSource Begin(string message,bool starting=false)
    {
        var cts=new CancellationTokenSource();operation=cts;launchRunning=starting;
        progress.IsIndeterminate=true;progress.Value=0;status.Text=message;Update();return cts;
    }
    private void End(CancellationTokenSource cts)
    {
        operation=null;launchRunning=false;cts.Dispose();progress.IsIndeterminate=false;Update();
    }
    private void ShowReport(object value)=>report.Text=JsonSerializer.Serialize(value,Codec.Json);

    private async Task CheckAsync()
    {
        if(operation is not null||LaunchAttempted)return;
        InvalidatePreparation();catalog=null;readiness=null;checks.ItemsSource=null;report.Clear();
        initializing=true;
        try{packages.Items.Clear();fileHash.Clear();signerHash.Clear();}
        finally{initializing=false;}
        identity.Text="Reading local hardware...";
        var cts=Begin("Checking Lenovo catalog and local readiness...");
        try
        {
            var result=await Task.Run(()=>actions.Catalog(cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            FirmwareReadinessReport? observed=null;
            if(result.Status=="ReviewCandidates"&&result.Warnings.Length==0)
            {
                status.Text="Checking local power, encryption, restart and boot state...";
                observed=await Task.Run(actions.Preflight);
                cts.Token.ThrowIfCancellationRequested();
            }
            catalog=result;readiness=observed;checks.ItemsSource=observed?.Checks;
            identity.Text=$"Machine type {result.MachineType} | Windows {result.WindowsVersion} | Installed BIOS {result.InstalledBios}";
            initializing=true;
            try
            {
                foreach(var candidate in result.Candidates)
                    packages.Items.Add(new ComboBoxItem{Content=$"{candidate.Version} | {candidate.Id} | {candidate.Comparison}",Tag=candidate});
                if(result.Candidates.Length==1&&result.Status=="ReviewCandidates"&&result.Warnings.Length==0)
                    packages.SelectedIndex=0;
            }
            finally{initializing=false;}
            ShowReport(new{Catalog=result,Preflight=observed});
            status.Text=$"{result.Status} | {result.Candidates.Length} candidate(s) | Preflight: {observed?.Status??"Not tested"}. No firmware changed.";
        }
        catch(OperationCanceledException){identity.Text="No current local check.";status.Text="Check cancelled.";}
        catch(Exception ex){catalog=null;readiness=null;identity.Text="Check unavailable.";status.Text="Check unavailable ("+ex.GetType().Name+").";}
        finally{End(cts);}
    }
    private async Task PrepareAsync()
    {
        if(operation is not null||PrepareReason() is not null||catalog is null||Selected is not FirmwareCandidate selected||ApprovedMatches())return;
        var current=catalog;string hash=fileHash.Text.Trim(),signer=signerHash.Text.Trim(),destination=parent.Text.Trim();
        InvalidatePreparation();
        var cts=Begin("Refreshing catalog, then downloading the exact package...");
        var observer=new Progress<TransferProgress>(p=>{
            if(!ReferenceEquals(operation,cts)||cts.IsCancellationRequested)return;
            progress.IsIndeterminate=p.TotalBytes==0;
            if(p.TotalBytes>0)progress.Value=p.Percent;
            status.Text=p.TotalBytes>0?$"{p.Stage}: {p.Percent:F1}%":p.Stage;
        });
        try
        {
            // The download service re-reads the catalog and checks the exact
            // package hash and Authenticode before retaining a review manifest.
            var result=await Task.Run(()=>actions.Download(selected.Id,hash,destination,current,observer,cts.Token));
            ShowReport(new{Catalog=current,InitialPreflight=readiness,Download=result});
            cts.Token.ThrowIfCancellationRequested();
            if(result.Status!="DownloadedForReview"||result.Candidate!=selected||string.IsNullOrWhiteSpace(result.Directory)||
                string.IsNullOrWhiteSpace(result.PackagePath)||result.Signature is not {Status:"TrustedSignature",ExpectedHashMatches:true} sig||
                !FirmwareInstallPolicy.PinsMatch(hash,signer,sig.Sha256,sig.CertificateSha256))
            {
                status.Text=result.Status=="DownloadedForReview"?"Downloaded file or signer does not match the independently approved identity. Do not execute it; retained for manual review only.":result.Status+": "+result.Message;
                return;
            }
            downloaded=result;
            progress.IsIndeterminate=true;status.Text="Repeating package, signer, catalog, protected-path and preflight checks...";
            var review=await Task.Run(()=>actions.Inspect(result.Directory,hash,signer));
            ShowReport(new{Catalog=current,InitialPreflight=readiness,Download=result,Review=review});
            cts.Token.ThrowIfCancellationRequested();
            approved=review;
            if(review.Preflight is not null)checks.ItemsSource=review.Preflight.Checks;
            if(!ApprovedMatches())
            {
                approved=null;
                status.Text=review.Status=="ReviewBeforeLaunch"?"Review evidence differs from the selected pinned package; no launch approval.":review.Status+": "+review.Message;
                return;
            }
            progress.Value=100;status.Text="Package verified for operator review. No installer launched.";
        }
        catch(OperationCanceledException){InvalidatePreparation();status.Text="Preparation cancelled. Any retained downloaded package remains review-only.";}
        catch(Exception ex){InvalidatePreparation();status.Text="Preparation unavailable ("+ex.GetType().Name+"). No launch attempted.";}
        finally{End(cts);}
    }
    private async Task LaunchAsync()
    {
        if(operation is not null||!launch.IsEnabled||!allowLaunch||LaunchAttempted||PrepareReason() is not null||
            !ApprovedMatches()||reviewed.IsChecked!=true)return;
        if(!actions.Confirm(this))return;
        if(!ApprovedMatches()||PrepareReason() is not null||reviewed.IsChecked!=true)return;
        string path=downloaded!.Directory!,hash=fileHash.Text.Trim(),signer=signerHash.Text.Trim();
        var preview=approved!;
        LaunchAttempted=true;InvalidatePreparation();
        var cts=Begin("Repeating all launch checks before invoking the reviewed Lenovo installer...",true);
        try
        {
            var result=await Task.Run(()=>actions.Launch(path,hash,signer,preview));
            ShowReport(result);status.Text=result.Status+": "+result.Message;
        }
        catch(Exception ex){status.Text="Launch outcome unavailable ("+ex.GetType().Name+"). Inspect the vendor installer; no retry.";}
        finally{End(cts);}
    }
    private async Task PreflightOnlyAsync()
    {
        if(operation is not null||LaunchAttempted)return;
        // Standalone observations never authorize or extend an earlier review.
        InvalidatePreparation();readiness=null;checks.ItemsSource=null;
        var cts=Begin("Inspecting local power, encryption, restart and boot state...");
        try
        {
            var result=await Task.Run(actions.Preflight);
            cts.Token.ThrowIfCancellationRequested();
            checks.ItemsSource=result.Checks;ShowReport(result);
            status.Text=result.Status+". Standalone diagnostics; use Check BIOS update for a fresh catalog and readiness review.";
        }
        catch(OperationCanceledException){status.Text="Preflight cancelled.";}
        catch(Exception ex){status.Text="Preflight unavailable ("+ex.GetType().Name+").";}
        finally{End(cts);}
    }
    private async Task InspectLocalAsync()
    {
        if(operation is not null||LaunchAttempted)return;
        var picker=new OpenFileDialog{Title="Select BIOS package",Filter="Executable (*.exe)|*.exe",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        var cts=Begin("Checking SHA-256 and Windows Authenticode trust...");
        try
        {
            var result=await Task.Run(()=>FirmwareSignature.Inspect(picker.FileName));
            if(cts.IsCancellationRequested){status.Text="Inspection cancelled.";return;}
            ShowReport(result);status.Text=result.Status+": "+result.Message+" Standalone inspection does not approve installation.";
        }
        catch(Exception ex){status.Text="Inspection unavailable ("+ex.GetType().Name+").";}
        finally{End(cts);}
    }
}
