using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

public partial class MainWindow : Window
{
    private readonly WmiProvider provider = new();
    private Inventory? inventory;
    private bool busy;
    private StartupCredentialsView? startupCredentials;
    private bool writeAttempted,updateLaunchAttempted;
    private bool choicesFromApi,reopeningChoices;
    private readonly Dictionary<string,ChoiceReport> choiceCache=new(StringComparer.Ordinal);
    private readonly Func<Inventory,string,ChoiceReport> inspectChoices;
    private readonly DirectoryInventoryView directoryView;
    private readonly DashboardWorkspace dashboard;
    private bool Blocked=>busy||directoryView?.IsActive==true||dashboard?.IsActive==true;
    public MainWindow():this(null,null){}
    internal MainWindow(DirectoryInventoryView? directory,Func<Inventory,string,ChoiceReport>? inspect)
    {
        inspectChoices=inspect??provider.InspectChoices;
        InitializeComponent();
        directoryView=directory??new DirectoryInventoryView(false,true,RemoteDomainSession.Controller??"auto");
        DirectoryHost.Content=directoryView;
        directoryView.ActivityChanged+=()=>SetBusy(busy);
        directoryView.SessionChanged+=RefreshSessionInfo;
        dashboard=new DashboardWorkspace();
        DashboardHost.Content=dashboard;
        dashboard.ActivityChanged+=()=>SetBusy(busy);
        Title="Lenovo BIOS Manager | "+ApplicationUpdates.CurrentVersion(System.Reflection.Assembly.GetExecutingAssembly());
        Icon=UiBrand.Icon;
        foreach(var (button,glyph) in new (Button,string)[]{
            (ScanButton,"\uE72C"),(FirmwareButton,"\uE896"),(DomainSessionButton,"\uE77B"),
            (LocalComputerButton,"\uE7F8"),(AppUpdateButton,"\uE895"),
            (PasswordButton,"\uE72E"),(WimButton,"\uE7F1"),(BootButton,"\uE7E8"),
            (ProfileButton,"\uE8A5"),(CompareButton,"\uE8AB"),(ExportButton,"\uE74E")})UiBrand.IconButton(button,glyph);
        RefreshSessionInfo();
        Activated+=(_,_)=>RefreshSessionInfo();
        ThemePicker.SelectedIndex=PreferenceStore.Theme switch{"Light"=>1,"Dark"=>2,_=>0};
        if(PreferenceStore.MainSize is { } size){Width=size.Width;Height=size.Height;}
        LocalComputerName.Text=Environment.MachineName+" (local computer)";
        SetBusy(false);
        Closing+=(_,e)=>{
            if(busy||startupCredentials?.IsBusy==true||!directoryView.CanClose||dashboard.IsActive){e.Cancel=true;Status.Text="An inventory or firmware operation is running. Finish it before closing.";return;}
            PreferenceStore.SaveSize(RestoreBounds.Width,RestoreBounds.Height);
        };
        Closed+=(_,_)=>{directoryView.Shutdown();dashboard.Shutdown();};
        // No network/hardware request merely from opening the shell or selecting a tab.
    }
    internal void ShowStartupCredentials(StartupCredentialsView? view=null)
    {
        if(startupCredentials is not null)return;
        startupCredentials=view??new StartupCredentialsView();
        Workspace.Visibility=Visibility.Collapsed;
        StartupCredentialsHost.Content=startupCredentials;
        StartupCredentialsHost.Visibility=Visibility.Visible;
        startupCredentials.Completed+=async dc=>{
            StartupCredentialsHost.Visibility=Visibility.Collapsed;StartupCredentialsHost.Content=null;
            startupCredentials=null;Workspace.Visibility=Visibility.Visible;
            RefreshSessionInfo();
            if(dc is not null)
            {
                Navigation.SelectedItem=ComputersTab;
                await directoryView.ReloadSessionAsync(dc);
            }
        };
    }

    private void RefreshSessionInfo()=>SessionInfo.Text=RemoteDomainSession.Description+" | "+BiosPasswordSession.Description+" | Version "+UiBrand.Version;
    private async void DomainSessionClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        var session=new RemoteDomainSessionWindow(){Owner=this};
        if(session.ShowDialog()==true)
        {
            RefreshSessionInfo();
            Navigation.SelectedItem=ComputersTab;
            await directoryView.ReloadSessionAsync(session.ConnectedController);
        }
        RefreshSessionInfo();
    }
    private void NavigationChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!ReferenceEquals(e.Source,Navigation)||directoryView is null)return;
        if(Navigation.SelectedItem!=ComputersTab)directoryView.CancelQueuedChecks();
    }
    private void SetBusy(bool value)
    {
        busy=value;
        bool idle=!Blocked;
        Navigation.IsEnabled=!busy;
        directoryView.IsEnabled=!busy&&!dashboard.IsActive;
        dashboard.IsEnabled=!busy&&!directoryView.IsActive;
        foreach(TabItem page in Navigation.Items)
            page.IsEnabled=!dashboard.IsActive||ReferenceEquals(page,DashboardTab);
        foreach(var button in new[]{ScanButton,LocalComputerButton,BootButton,FirmwareButton,WimButton,DomainSessionButton,
            AppUpdateButton,PasswordButton})
            button.IsEnabled=idle;
        ThemePicker.IsEnabled=idle;
        ExportButton.IsEnabled=idle&&inventory?.Settings.Length>0;
        CompareButton.IsEnabled=idle&&inventory?.Settings.Length>0;
        ProfileButton.IsEnabled=idle&&inventory?.IsLenovo==true&&inventory.Settings.Length>0;
        SettingsGrid.IsEnabled=SearchBox.IsEnabled=idle;
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        if(SettingsGrid is null||ApplyButton is null||Choices is null)return;
        var selected = SettingsGrid.SelectedItem as Setting;
        if(SettingsGrid.SelectedItems.Count>1)
        {
            Choices.IsEnabled=false;
            var rows=SettingsGrid.SelectedItems.OfType<Setting>().ToArray();
            string? batchReason=Blocked?"Wait for the current operation.":
                writeAttempted?"A BIOS write was already attempted in this session.":
                !WmiProvider.IsAdministrator()?"Run as administrator.":
                inventory is null||!RemoteSettingBatch.CanReview(inventory,rows)?"Select distinct supported settings; overlapping aliases are blocked.":null;
            ApplyButton.IsEnabled=batchReason is null;
            string batchLabel="Review ("+rows.Length+")";
            if(!Equals(System.Windows.Automation.AutomationProperties.GetName(ApplyButton),batchLabel))
                UiBrand.IconButton(ApplyButton,"\uE73E",batchLabel);
            ApplyButton.ToolTip=batchReason??"Read the selected firmware choices and review a batch.";
            if(ApplyReason is not null)ApplyReason.Text=batchReason??"Review selected changes before one Apply.";
            if(ValueHelp is not null)ValueHelp.Text="";
            return;
        }
        bool api=inventory?.IsLenovo==true&&inventory.HasClass("Lenovo_GetBiosSelections");
        Choices.IsEnabled=!Blocked&&selected is not null&&(api||Choices.Items.Count>0);
        string? reason=ApplyAvailability.Reason(inventory,selected,Choices.SelectedItem as string,
            Choices.Items.Cast<string>().ToArray(),choicesFromApi,WmiProvider.IsAdministrator(),Blocked,writeAttempted);
        ApplyButton.IsEnabled=reason is null;
        string label=inventory?.PasswordState is uint mask&&mask!=0?"Apply with SVP":"Apply";
        if(!Equals(System.Windows.Automation.AutomationProperties.GetName(ApplyButton),label))
            UiBrand.IconButton(ApplyButton,"\uE73E",label);
        ApplyButton.ToolTip=reason??"Review and confirm the selected firmware change.";
        if(ApplyReason is not null)ApplyReason.Text=reason??"Ready to review and confirm the change.";
        if(ValueHelp is not null)ValueHelp.Text=selected is null?"":Choices.SelectedItem is string value?
            "New value — "+BiosSettingHelp.ValueSummary(selected.Name,value):
            "Current value — "+selected.CurrentValueDescription;
    }
    private async Task ScanAsync()
    {
        if(Blocked)return;
        Navigation.SelectedItem=BiosTab;
        inventory=null;choiceCache.Clear();SettingsGrid.ItemsSource=null;
        LocalComputerName.Text=Environment.MachineName+" (local computer)";
        DeviceInfo.Text="Reading local BIOS...";Capabilities.Text="";Diagnostics.Clear();
        SetBusy(true);Status.Text="Reading local WMI...";
        try
        {
            PresentInventory(await Task.Run(provider.Scan));
        }
        catch (Exception ex) { DeviceInfo.Text = "Inventory unavailable"; Capabilities.Text = ""; Diagnostics.Text = ex.ToString(); Status.Text = "Scan failed."; }
        finally { SetBusy(false); }
    }
    internal void PresentInventory(Inventory loaded)
    {
            // Never retain a selection or its authorization flag across a new scan.
            SettingsGrid.SelectedItem=null;Choices.ItemsSource=null;choicesFromApi=false;
            choiceCache.Clear();inventory=loaded;
            Navigation.SelectedItem=BiosTab;
            LocalComputerName.Text=Environment.MachineName+" (local) | "+loaded.Model+" | BIOS "+loaded.BiosVersion;
            DeviceInfo.Text = $"{inventory.Manufacturer} | {inventory.Model} {inventory.ProductName} | BIOS {inventory.BiosVersion}";
            Capabilities.Text = $"{inventory.Settings.Length} settings | {inventory.Classes.Length} WMI classes | {inventory.PasswordDescription} | {(WmiProvider.IsAdministrator()?"Administrator":"Read-only (not elevated)")}";
            var report=BiosCapabilities.Inspect(inventory);
            Diagnostics.Text=string.Join(Environment.NewLine,new[]{ $"Family hint: {report.FamilyHint}" }
                .Concat(report.Features.Select(f=>$"{f.Feature}: {f.Detection} — {f.Note}"))
                .Concat(inventory.Warnings).Concat(inventory.Classes));
            Filter();
            Status.Text = inventory.Settings.Length == 0 ? "No BIOS settings available. See diagnostics." : "Inventory loaded. Export or select a setting.";
            SetBusy(busy);
    }
    private void FirmwareClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        var dialog=new FirmwareUpdateWindow(!writeAttempted){Owner=this};
        dialog.ShowDialog();
        if(dialog.LaunchAttempted){writeAttempted=true;Close();}
    }
    private async void PasswordClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        var dialog=new BiosPasswordSessionWindow(allowRotation:!writeAttempted){Owner=this};
        dialog.ShowDialog();
        RefreshSessionInfo();
        if(dialog.WriteAttempted){writeAttempted=true;await ScanAsync();Status.Text="Password operation attempted. Verify BIOS before further writes.";}
    }
    private async void ProfileClick(object sender,RoutedEventArgs e)
    {
        if(Blocked||inventory is null)return;
        var dialog=new SmartProfileWindow(inventory,!writeAttempted){Owner=this};
        dialog.ShowDialog();
        if(dialog.WriteAttempted){writeAttempted=true;await ScanAsync();Status.Text="Profile operation attempted. Verify firmware before further writes.";}
    }
    private void AppUpdateClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        var dialog=new ApplicationUpdateWindow(!writeAttempted&&!updateLaunchAttempted,autoCheck:true){Owner=this};
        dialog.ShowDialog();
        updateLaunchAttempted|=dialog.LaunchAttempted;
        if(dialog.VersionStarted)Close();
        else if(dialog.LaunchAttempted)Status.Text="Update startup not confirmed. Current version retained. Inspect the candidate process before another BIOS operation.";
    }
    private void ThemeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!IsLoaded||ThemePicker.SelectedItem is not ComboBoxItem item)return;
        string theme=item.Tag as string??"System";
        App.ApplyTheme(theme);
        if(!PreferenceStore.SaveTheme(theme))Status.Text=PreferenceStore.LastError??"Theme changed for this session only.";
    }
    private void LocalComputerClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        Navigation.SelectedItem=BiosTab;
    }
    private void WimClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        new WimPreparationWindow(){Owner=this}.ShowDialog();
    }
    private async void BootClick(object sender,RoutedEventArgs e)
    {
        if(Blocked)return;
        SetBusy(true);Status.Text="Reading firmware boot variables...";
        try
        {
            var report=await Task.Run(FirmwareBootReader.Read);
            new BootInventoryWindow(report){Owner=this}.ShowDialog();
            Status.Text="Boot Manager closed. Reopen to inspect current firmware boot variables.";
        }
        catch(Exception ex){Status.Text=$"Boot inventory failed: {ex.Message}";}
        finally{SetBusy(false);}
    }
    private async void ScanClick(object sender,RoutedEventArgs e) => await ScanAsync();
    private void FilterChanged(object sender,TextChangedEventArgs e) { if (SettingsGrid is not null) Filter(); }
    private void Filter()
    {
        var query = SearchBox.Text.Trim();
        SettingsGrid.ItemsSource = inventory?.Settings.Where(s=>s.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||s.DisplayValue.Contains(query,StringComparison.OrdinalIgnoreCase)||s.Description.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    private void SelectedChanged(object sender,SelectionChangedEventArgs e)
    {
        if (Choices is null || SelectedInfo is null) return;
        choicesFromApi=false;
        Choices.ItemsSource = null; Choices.IsEnabled = false;
        if(SettingsGrid.SelectedItems.Count>1)
            SelectedInfo.Text=SettingsGrid.SelectedItems.Count+" settings selected. Review their choices together; unchanged rows will be skipped.";
        else if(SettingsGrid.SelectedItem is Setting s)
        {
            SelectedInfo.Text=$"{s.Name} = {s.DisplayValue} | {(Policy.IsPilotSetting(s.Name)?"Pilot allow-list":"Inventory only")}\n{s.Description}";
            // The desktop list is in the already-read row. Selection is a
            // pure in-memory operation; never initiate WMI here.
            if(inventory?.HasClass("Lenovo_GetBiosSelections")==false)
            {
                var options=DesktopOptions.Read(s);
                Choices.ItemsSource=options?.Values??LegacyChoices.Read(s.Raw);
                Choices.IsEnabled=!Blocked&&Choices.Items.Count>0;
            }
            else if(choiceCache.TryGetValue(s.Name,out var cached))
            {
                choicesFromApi=cached.EligibleForPilot;
                Choices.ItemsSource=cached.Choices;
            }
        }
        else SelectedInfo.Text="Select a setting to inspect.";
        UpdateButtons();
    }
    private void ChoiceChanged(object sender,SelectionChangedEventArgs e) => UpdateButtons();
    private async void ChoicesOpened(object sender,EventArgs e)
    {
        if(reopeningChoices||Blocked||SettingsGrid.SelectedItems.Count!=1||inventory is null||!inventory.IsLenovo||
            !inventory.HasClass("Lenovo_GetBiosSelections")||SettingsGrid.SelectedItem is not Setting selected)return;
        if(choiceCache.ContainsKey(selected.Name))return;
        var current=inventory;
        choicesFromApi=false;
        Choices.IsDropDownOpen=false;
        SetBusy(true);Choices.ItemsSource=null;Status.Text="Reading firmware choices...";
        bool open=false;
        try
        {
            var report=await Task.Run(()=>inspectChoices(current,selected.Name));
            if(!ReferenceEquals(current,inventory)||!Equals(SettingsGrid.SelectedItem,selected))return;
            // Cache only successful explicit API results, within this exact inventory.
            if(report.EligibleForPilot&&report.Choices.Length>0)
                choiceCache[selected.Name]=report;
            choicesFromApi=report.EligibleForPilot;
            Choices.ItemsSource=report.Choices;
            Status.Text=$"{report.Source}: {report.Note}";
            open=report.Choices.Length>0;
        }
        catch(Exception ex){Status.Text=$"Selection query failed: {ex.GetType().Name}.";}
        finally{SetBusy(false);}
        if(open&&!Blocked&&ReferenceEquals(current,inventory)&&Equals(SettingsGrid.SelectedItem,selected))
        {
            reopeningChoices=true;
            try{Choices.IsDropDownOpen=true;}
            finally{reopeningChoices=false;}
        }
    }
    private async void CompareClick(object sender,RoutedEventArgs e)
    {
        if (inventory is null || Blocked) return;
        var dialog = new OpenFileDialog { Filter = "JSON inventory (*.json)|*.json", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        var current = inventory;
        SetBusy(true);
        Status.Text = "Comparing snapshots (read only)...";
        try
        {
            var report = await Task.Run(() => ProfileComparison.Compare(ProfileComparison.LoadSnapshot(dialog.FileName),current));
            new ComparisonWindow(report) { Owner = this }.ShowDialog();
            Status.Text = report.Compliant ? "Snapshot matches." : $"Comparison: {report.Differences.Length} differences. Review report.";
        }
        catch (Exception ex) { Status.Text = $"Comparison failed: {ex.Message}"; }
        finally { SetBusy(false); }
    }
    private void ExportClick(object sender,RoutedEventArgs e)
    {
        if (inventory is null || Blocked) return;
        var dialog=new SaveFileDialog{Filter="JSON inventory (*.json)|*.json",FileName=$"BIOS-{DateTime.Now:yyyyMMdd-HHmmss}.json",AddExtension=true,OverwritePrompt=true};
        if(dialog.ShowDialog(this)!=true)return;
        try { Codec.WriteInventory(dialog.FileName,inventory); Status.Text=$"Exported: {dialog.FileName}"; }
        catch(Exception ex){Status.Text=$"Export failed (choose a new file): {ex.Message}";}
    }
    private async Task ReviewLocalBatchAsync()
    {
        if(Blocked||writeAttempted||!ApplyButton.IsEnabled||inventory is null||!WmiProvider.IsAdministrator())return;
        var approved=inventory;
        var rows=SettingsGrid.SelectedItems.OfType<Setting>().ToArray();
        if(rows.Length<2||!RemoteSettingBatch.CanReview(approved,rows))return;
        var names=rows.Select(s=>s.Name).ToArray();
        SetBusy(true);Status.Text="Reading explicit firmware choices for the selected settings...";
        try
        {
            var review=await Task.Run(()=>AuthenticatedSettingManager.ReviewBatch(approved,names));
            var window=new RemoteSettingWindow(review){Owner=this};
            window.ShowDialog();
            if(window.Attempted)
            {
                writeAttempted=true;inventory=null;choiceCache.Clear();SettingsGrid.ItemsSource=null;
                DeviceInfo.Text="Local write attempted. Scan BIOS explicitly to verify.";
                Capabilities.Text="";
                Status.Text=(window.Result?.Status??"ReviewRequired")+": "+(window.Result?.Message??"Inspect BIOS before another operation.");
                if(window.Result?.BackupPath is string path)Diagnostics.Text+="\nIntent: "+path;
            }
            else Status.Text="Local batch review closed. No write attempted.";
        }
        catch(Exception ex){Status.Text="Batch review unavailable: "+ex.GetType().Name+". Scan again.";}
        finally{SetBusy(false);RefreshSessionInfo();}
    }

    private async void ApplyClick(object sender,RoutedEventArgs e)
    {
        if(Blocked||writeAttempted||!ApplyButton.IsEnabled||inventory is null||!WmiProvider.IsAdministrator())return;
        if(SettingsGrid.SelectedItems.Count>1){await ReviewLocalBatchAsync();return;}
        if(SettingsGrid.SelectedItem is not Setting selected||Choices.SelectedItem is not string value)return;
        bool desktop=DesktopSettingPolicy.IsCandidate(inventory);
        if(!desktop&&!choicesFromApi)return;
        var change=new Change(selected.Name,desktop?selected.DisplayValue:selected.Value,value);
        if(desktop&&DesktopSettingPolicy.Validate(inventory,change) is string desktopError)
        {Status.Text=desktopError;return;}
        if(inventory.PasswordState!=0)
        {
            var authenticatedError=desktop?DesktopSettingPolicy.Validate(inventory,change):
                AuthenticatedSettings.Validate(inventory,change,Choices.Items.Cast<string>().ToArray());
            if(authenticatedError is not null){Status.Text=authenticatedError;return;}
            var dialog=new AuthenticatedSettingWindow(inventory,change,desktop){Owner=this};
            dialog.ShowDialog();
            if(dialog.WriteAttempted)
            {
                writeAttempted=true;await ScanAsync();
                Status.Text=dialog.Result is ApplyResult result?result.Status+": "+result.Message:
                    "Authenticated write attempted; inspect firmware before any further write.";
            }
            return;
        }
        var error=desktop?DesktopSettingPolicy.Validate(inventory,change):Policy.Validate(inventory,change,Choices.Items.Cast<string>().ToArray());
        if(error is not null){Status.Text=error;return;}
        if(MessageBox.Show(this,$"{change.Name}\nCurrent: {change.Expected}\nNew: {change.Desired}\n\nA snapshot will be saved before writing. Ensure no other BIOS management tool is running or has pending changes. No automatic restart. Apply this one setting?","Confirm firmware change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        SetBusy(true); Status.Text="Rechecking and applying one firmware setting..."; writeAttempted=true;
        var approved=inventory;
        try {var result=await Task.Run(()=>desktop?AuthenticatedSettingManager.ApplyDesktop(approved,change,""):
            new ChangeService(provider).Apply(change,WmiProvider.BackupDirectory)); Status.Text=$"{result.Status}: {result.Message}"; if(result.BackupPath is not null)Diagnostics.Text+=$"\nBackup: {result.BackupPath}";}
        catch(Exception ex){Status.Text=$"Operation failed: {ex.Message}. Inspect BIOS before retrying.";}
        finally{SetBusy(false);}
    }
}
