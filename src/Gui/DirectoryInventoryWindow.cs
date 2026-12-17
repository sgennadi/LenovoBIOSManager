using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class DirectoryComputerView:INotifyPropertyChanged
{
    internal DirectoryComputer Computer{get;}
    internal DirectoryAccessObservation? Observation{get;private set;}
    internal RemoteDiagnostic? LastRead{get;private set;}
    public string Bios=>LastRead?.BiosLabel??"Not tested";
    private readonly string initial;
    public string Name=>Computer.Name;
    public string DnsHostName=>Computer.DnsHostName;
    public string OperatingSystem=>Computer.OperatingSystem;
    public string Account=>Computer.State;
    public string LastActivity=>Computer.LastLogonUtc is DateTimeOffset last&&last<=DateTimeOffset.UtcNow?
        last.ToLocalTime().ToString("yyyy-MM-dd"):"Unknown";
    public string Access=>Observation?.State??initial;
    // Use the newest real observation, not an AD name or an assumed vendor.
    // An unsuccessful newer observation must not label a device as verified.
    private RemoteDiagnostic? LatestDiagnostic=>LastRead is { } read&&
        (Observation is null||read.CheckedUtc>=Observation.CheckedUtc)?read:Observation?.Diagnostic;
    public string Manufacturer=>LatestDiagnostic is {Identity:RemoteCheck.Confirmed} evidence?
        evidence.Manufacturer switch
        {
            RemoteMaker.Lenovo=>"Lenovo",
            RemoteMaker.Other=>"Not Lenovo",
            _=>"Unknown"
        }:Observation is null&&LastRead is null?"Not checked":"Unknown";
    public string Checked=>Observation?.CheckedUtc.ToLocalTime().ToString("HH:mm:ss")??"";
    public string Detail=>
        (Observation is null?"No access observation yet.":Observation.State+" | "+Observation.CheckedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+
            "\n"+(Observation.Diagnostic?.Detail??Observation.Detail))+
        (LastRead is null?"":"\n\nLast explicit BIOS read:\n"+LastRead.Detail);
    internal DirectoryComputerView(DirectoryComputer computer,string? domain)
    {Computer=computer;initial=DirectoryAccess.InitialState(computer,domain);}
    internal void Observe(DirectoryAccessObservation observation)
    {
        Observation=observation;
        foreach(var name in new[]{nameof(Access),nameof(Manufacturer),nameof(Checked),nameof(Detail)})
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
    }
    internal void RecordRead(RemoteDiagnostic evidence)
    {
        LastRead=evidence;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Bios)));
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Manufacturer)));
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Detail)));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class DirectoryInventoryView:UserControl
{
    private readonly TextBox controller=new(){Text="auto"},prefix=new(),baseDn=new(),host=new(){MaxLength=253},
        filter=new(){MinWidth=150,MaxLength=256};
    private readonly TextBox pageInput=new(){Width=48,MaxLength=6,VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center};
    private readonly TextBlock pageTotal=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,0,0)};
    private readonly Button pageGo=MakeButton("Go");
    private readonly ComboBox osFilter=new(){MinWidth=110,ItemsSource=new[]{"All OS","Windows 11","Windows 10","Windows Server","Windows","Linux"},SelectedIndex=0},
        accountFilter=new(){MinWidth=100,ItemsSource=new[]{"All accounts","Enabled","Disabled","Unknown"},SelectedIndex=0},
        activityFilter=new(){MinWidth=120,ItemsSource=DirectoryInventoryPolicy.ActivityFilters(),SelectedIndex=0},
        manufacturerFilter=new(){MinWidth=100,ItemsSource=new[]{"All manufacturers","Lenovo","Not Lenovo","Unknown","Not checked"},SelectedIndex=0},
        accessFilter=new(){MinWidth=120,ItemsSource=new[]{"All statuses","Online","No access","No response","WMI unavailable","Authentication issue","Identity mismatch","Not Lenovo","Not checked","Not eligible","Disabled","Unknown"},SelectedIndex=0};
    private readonly CheckBox autoCheck=new(){Content="Auto-check page",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,4,0)};
    private readonly CheckBox autoRead=new(){Content="Auto-read BIOS",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,4,0)};
    private readonly System.Windows.Threading.DispatcherTimer selectionReadTimer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private string? queuedReadTarget;
    private readonly Func<string,string?,RemoteInventoryReport> scanManual;
    private readonly bool sessionReader;
    private Func<string,string,string?,DirectoryInventoryReport> listComputers;
    private readonly Func<IEnumerable<string>,Action<DirectoryAccessObservation>,CancellationToken,Task> checkPage;
    private readonly Func<IEnumerable<string>,Action<DirectoryAccessObservation>,CancellationToken,Task<bool>> checkScope;
    private readonly bool autoProbe;
    private bool lastActive;
    internal event Action? ActivityChanged;
    internal event Action? SessionChanged;
    internal bool IsActive=>busy||Checking;
    internal bool CanClose=>!busy;
    private Window DialogOwner=>Window.GetWindow(this)??throw new InvalidOperationException("Directory view is not attached to a window.");
    private bool synchronizingSelection,updatingScope,closed;
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly TextBlock rosterInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)};
    private readonly TextBlock checkInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)};
    private readonly DataGrid computers=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Extended,EnableRowVirtualization=true,MinHeight=80};
    private readonly Expander details=new(){Header="Details / diagnostics",IsExpanded=false};
    private readonly TextBlock selectedDiagnostic=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
    private readonly TextBlock resultDiagnostic=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
    private readonly TextBlock remoteSummary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,4)};
    private readonly DataGrid remoteSettings=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Extended,MinHeight=64};
    private readonly Grid remoteResult=new(){Visibility=Visibility.Collapsed};
    private readonly TextBlock editReason=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,4)};
    private readonly Button expandSettings=MakeButton("Expand BIOS"),editSetting=MakeButton("Edit / Apply...");
    private readonly RowDefinition rosterHeight=new(){Height=new GridLength(1,GridUnitType.Star)},
        splitterHeight=new(){Height=new GridLength(0)},resultHeight=new(){Height=GridLength.Auto};
    private readonly DockPanel rosterArea=new();
    private readonly GridSplitter resultSplitter=new(){Height=7,HorizontalAlignment=HorizontalAlignment.Stretch,
        VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,
        ResizeBehavior=GridResizeBehavior.PreviousAndNext,ShowsPreview=true,Visibility=Visibility.Collapsed};
    private bool expandedSettings;
    private GridLength savedRosterHeight,savedResultHeight;
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button search=MakeButton("Refresh AD"),scan=MakeButton("Read BIOS"),
        copy=MakeButton("Copy JSON"),export=MakeButton("Export JSON..."),close=MakeButton("Close"),
        discover=MakeButton("Select DC..."),browse=MakeButton("Select OU..."),compliance=MakeButton("Compliance..."),deployment=MakeButton("Plan deployment..."),firmware=MakeButton("Smart BIOS Update..."),
        previous=MakeButton("Previous"),next=MakeButton("Next"),check=MakeButton("Check status"),
        checkMatching=MakeButton("Check matching");
    private readonly Button session=MakeButton("Domain Session"),enterprise=MakeButton("Inventory jobs...");
    private readonly MenuItem captureProfileItem=new(){Header="Save Smart Profile..."};
     private string? lastRemoteRequested;
    private readonly TextBlock sessionInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
    private readonly TextBlock targetInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,3)};
    private readonly ComboBox degree=new(){Width=62,ItemsSource=new[]{1,2,4,8},SelectedItem=4};
    private readonly StackPanel parallelOptions=new(){Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed};
    private DirectoryContextReport? authenticatedContext;
    private readonly ProgressBar progress=new(){Height=6};
    private readonly StackPanel fields=new();
    private bool busy;
    private CancellationTokenSource? checkCancellation;
    private DirectoryInventoryReport? directory;
    private DirectoryComputerView[] roster=[],pageRows=[];
    private RosterAccessCounts accessCounts;
    private readonly DirectoryStaticFilterCache<DirectoryComputerView> staticFilter=new(row=>row.Computer);
    private int page,filteredCount;
    private object? reportValue;
    private bool Checking=>checkCancellation is not null;

    internal DirectoryInventoryView(bool autoLoad,bool embedded,string initialController="auto"):
        this(RemoteBiosInventory.ScanManual,ActiveDirectoryInventory.CreateRosterReader(),
            RemoteBiosInventory.CheckAccessPageAsync,autoLoad,initialController,embedded,true,RemoteBiosInventory.CheckAccessScopeAsync){sessionReader=true;}
    internal DirectoryInventoryView(Func<string,string?,RemoteInventoryReport> scanManual,
        Func<string,string,string?,DirectoryInventoryReport> listComputers,
        Func<IEnumerable<string>,Action<DirectoryAccessObservation>,CancellationToken,Task> checkPage,
        bool autoLoad,string initialController="auto",bool embedded=false,bool? autoProbe=null,
        Func<IEnumerable<string>,Action<DirectoryAccessObservation>,CancellationToken,Task<bool>>? checkScope=null)
    {
        this.scanManual=scanManual;this.listComputers=listComputers;this.checkPage=checkPage;
        this.checkScope=checkScope??((targets,report,token)=>DirectoryAccess.CheckScopeAsync(targets,checkPage,report,token));
        this.autoProbe=autoProbe??autoLoad;
        controller.Text=initialController;
        UseLayoutRounding=true;FontSize=13;
        HorizontalAlignment=HorizontalAlignment.Stretch;
        VerticalAlignment=VerticalAlignment.Stretch;
        HorizontalContentAlignment=HorizontalAlignment.Stretch;VerticalContentAlignment=VerticalAlignment.Stretch;
        // Fluent's content presenter can otherwise measure content at its
        // desired height instead of passing the available viewport to star rows.
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Stretch);
        presenter.SetBinding(ContentPresenter.ContentProperty,new Binding("Content"){RelativeSource=new RelativeSource(RelativeSourceMode.TemplatedParent)});
        Template=new ControlTemplate(typeof(UserControl)){VisualTree=presenter};
        var root=new Grid{Margin=new Thickness(embedded?0:14)};
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        root.RowDefinitions.Add(rosterHeight);root.RowDefinitions.Add(splitterHeight);
        root.RowDefinitions.Add(resultHeight);root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="Remote BIOS inventory",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{Text="AD accounts load when connecting. Status checks verify identity and namespace access. Selecting one computer reads its BIOS when Auto-read BIOS is enabled.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)});
        sessionInfo.Text=RemoteDomainSession.Description;
        heading.Children.Add(sessionInfo);
        if(embedded)heading.Visibility=Visibility.Collapsed;
        root.Children.Add(heading);
        var searchRow=new WrapPanel();
        UiBrand.IconButton(session,"\uE77B");
        foreach(var (button,glyph) in new (Button,string)[]{(discover,"\uE968"),(browse,"\uE8B7"),(search,"\uE72C"),
            (compliance,"\uE9F9"),(deployment,"\uE8A5"),(firmware,"\uE896"),(previous,"\uE76B"),(next,"\uE76C")})UiBrand.IconButton(button,glyph);
        searchRow.Children.Add(session);searchRow.Children.Add(search);
        fields.Children.Add(searchRow);
        var scope=new StackPanel();
        AddField(scope,"Domain controller (auto or FQDN)",controller);
        AddField(scope,"Optional server-side computer prefix",prefix);
        AddField(scope,"Search base DN (optional; default domain)",baseDn);
        var scopeActions=new WrapPanel();
        scopeActions.Children.Add(discover);scopeActions.Children.Add(browse);scope.Children.Add(scopeActions);
        fields.Children.Add(new Expander{Header="Directory scope",Content=scope,Margin=new Thickness(0,3,0,3)});
        var fleetActions=new WrapPanel();
        UiBrand.IconButton(enterprise,"\uE9F9");SetId(enterprise,"EnterpriseInventoryJobs","Persistent fleet inventory jobs");
        foreach(var b in new[]{enterprise,compliance,deployment,firmware})fleetActions.Children.Add(b);
        fields.Children.Add(new Expander{Header="Fleet actions",Content=fleetActions,Margin=new Thickness(0,3,0,3)});
        var scroll=new ScrollViewer{Content=fields,MaxHeight=200,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(scroll,Dock.Top);rosterArea.Children.Add(scroll);

        var rosterPanel=new DockPanel();
        var filters=new StackPanel();
        var filterRow=new WrapPanel();
        SetId(filter,"RosterFilter","Filter computer, DNS, OS or OU");
        SetId(osFilter,"OsFilter","Operating system filter");
        SetId(accountFilter,"AccountFilter","AD account filter");
        SetId(activityFilter,"ActivityFilter","Replicated AD last-logon activity filter, approximate");
        SetId(accessFilter,"AccessFilter","Access status filter");
        SetId(manufacturerFilter,"ManufacturerFilter","Manufacturer filter");
        SetId(autoCheck,"AutoCheckPage","Automatically check first or explicitly selected page");
        foreach(var (label,element) in new (string,FrameworkElement)[]{("Search",filter),("OS",osFilter),("Account",accountFilter),("Status",accessFilter),("Manufacturer",manufacturerFilter),("AD activity",activityFilter)})
        {
            var item=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,8,4)};
            item.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,5,0)});
            item.Children.Add(element);filterRow.Children.Add(item);
        }
        filters.Children.Add(filterRow);
        var paging=new WrapPanel();
        SetId(search,"RefreshDirectory","Refresh directory accounts");
        SetId(previous,"PreviousRosterPage","Previous page");
        SetId(next,"NextRosterPage","Next page");
        SetId(check,"CheckRosterStatus","Check or stop current page");
        SetId(checkMatching,"CheckMatchingRosterStatus","Check every eligible computer matching the current filters");
        checkMatching.ToolTip="Read-only WMI access check for all eligible matches at start, not just this page. Stop check cancels queued targets. No BIOS settings are read.";
        SetId(rosterInfo,"RosterInfo","Directory list summary");
        SetId(checkInfo,"CheckInfo","Access check summary");
        paging.Children.Add(previous);paging.Children.Add(next);
        SetId(pageInput,"RosterPageNumber","Page number");
        SetId(pageGo,"GoToRosterPage","Go to page");
        pageGo.ToolTip="Jump to a page in the current filtered AD list.";
        var directPage=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,4,4)};
        directPage.Children.Add(new TextBlock{Text="Page",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,4,0)});
        directPage.Children.Add(pageInput);directPage.Children.Add(pageTotal);directPage.Children.Add(pageGo);
        paging.Children.Add(directPage);
        paging.Children.Add(check);paging.Children.Add(checkMatching);
        paging.Children.Add(autoCheck);
        SetId(autoRead,"AutoReadBios","Read BIOS automatically when selecting one computer");
        paging.Children.Add(autoRead);filters.Children.Add(paging);
        selectionReadTimer.Tick+=async(_,_)=>{
            string? target=queuedReadTarget;
            CancelSelectionRead();
            if(target is not null&&autoRead.IsChecked==true&&!closed&&!busy&&IsVisible&&IsEnabled&&
                computers.SelectedItems.Count==1&&host.Text.Trim().Equals(target,StringComparison.OrdinalIgnoreCase)&&
                scan.IsEnabled)await ScanAsync();
        };
        autoRead.Unchecked+=(_,_)=>CancelSelectionRead();
        autoRead.Checked+=(_,_)=>QueueSelectionRead();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)CancelSelectionRead();};
        filters.Children.Add(rosterInfo);filters.Children.Add(checkInfo);
        var filterScroll=new ScrollViewer{Content=filters,MaxHeight=160,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        DockPanel.SetDock(filterScroll,Dock.Top);rosterPanel.Children.Add(filterScroll);
        SetId(computers,"DirectoryComputers","Directory computers");
        Column("Computer","Name",1.1);
        Column("DNS hostname","DnsHostName",1.7);
        Column("OS","OperatingSystem",1.3);
        Column("Account","Account",0.8);
        Column("Last AD logon","LastActivity",1.1);
        Column("Access","Access",1);
        Column("Manufacturer","Manufacturer",1.05);
        Column("BIOS read","Bios",0.9);
        Column("Checked","Checked",0.65);
        var rowStyle=new Style(typeof(DataGridRow));
        rowStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Detail")));
        computers.RowStyle=rowStyle;
        rosterPanel.Children.Add(computers);
        var scanArea=new StackPanel{Margin=new Thickness(0,8,0,6)};
        scanArea.Children.Add(targetInfo);
        SetId(host,"ManualComputerTarget","Computer name, FQDN or IP address");
        SetId(scan,"ReadRemoteBios","Read BIOS");
        host.ToolTip="Computer name, FQDN, IPv4 or IPv6. IP requires matching reverse/forward DNS for Kerberos.";
        var scanRow=new DockPanel();
        DockPanel.SetDock(scan,Dock.Right);scanRow.Children.Add(scan);scanRow.Children.Add(host);
        parallelOptions.Children.Add(new TextBlock{Text="Parallel BIOS reads",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,8,3)});
        parallelOptions.Children.Add(degree);
        scanArea.Children.Add(scanRow);scanArea.Children.Add(parallelOptions);
        DockPanel.SetDock(scanArea,Dock.Bottom);rosterArea.Children.Add(scanArea);rosterArea.Children.Add(rosterPanel);
        Grid.SetRow(rosterArea,2);root.Children.Add(rosterArea);
        SetId(resultSplitter,"RemoteSettingsSplitter","Resize computers and BIOS settings");
        resultSplitter.SetResourceReference(Control.BackgroundProperty,SystemColors.ControlDarkBrushKey);
        Grid.SetRow(resultSplitter,3);root.Children.Add(resultSplitter);
        report.MaxHeight=160;
        remoteSettings.Columns.Add(new DataGridTextColumn{Header="BIOS setting",Binding=new Binding("Name"),Width=new DataGridLength(2,DataGridLengthUnitType.Star)});
        remoteSettings.Columns.Add(new DataGridTextColumn{Header="Current value",Binding=new Binding("DisplayValue"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        remoteSettings.Columns.Add(new DataGridTextColumn{Header="Description",Binding=new Binding("Description"),Width=new DataGridLength(3,DataGridLengthUnitType.Star)});
        var remoteHelp=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4),MaxHeight=48,TextTrimming=TextTrimming.CharacterEllipsis};
        remoteSettings.SelectionChanged+=(_,_)=>{
            remoteHelp.Text=remoteSettings.SelectedItem is Setting setting?
                setting.Description+" | "+setting.CurrentValueDescription:"";
            RefreshProfileExport();
        };
        SetId(remoteSettings,"RemoteSettingsGrid","Remote BIOS settings");
        remoteResult.HorizontalAlignment=HorizontalAlignment.Stretch;remoteResult.VerticalAlignment=VerticalAlignment.Stretch;
        remoteSettings.HorizontalAlignment=HorizontalAlignment.Stretch;remoteSettings.VerticalAlignment=VerticalAlignment.Stretch;
        remoteResult.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        remoteResult.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star),MinHeight=64});
        remoteResult.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var resultHeading=new StackPanel();
        var headingRow=new DockPanel();
        DockPanel.SetDock(expandSettings,Dock.Right);headingRow.Children.Add(expandSettings);
        headingRow.Children.Add(new TextBlock{Text="Remote BIOS settings",FontWeight=FontWeights.SemiBold,
            VerticalAlignment=VerticalAlignment.Center});
        SetId(expandSettings,"ExpandRemoteSettings","Expand or restore remote BIOS settings");
        expandSettings.Click+=(_,_)=>ToggleSettingsPane();
        resultHeading.Children.Add(headingRow);resultHeading.Children.Add(remoteSummary);
        remoteSummary.MaxHeight=45;remoteSummary.TextTrimming=TextTrimming.CharacterEllipsis;
        remoteSummary.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Text"){Source=remoteSummary});
        headingRow.ToolTip="Select one or more supported rows (Ctrl / Shift), then Edit / Apply. Drag the divider to resize.";
        remoteResult.Children.Add(resultHeading);
        Grid.SetRow(remoteSettings,1);remoteResult.Children.Add(remoteSettings);
        Grid.SetRow(remoteHelp,2);remoteResult.Children.Add(remoteHelp);
        editSetting.IsEnabled=false;
        SetId(editSetting,"EditRemoteSetting","Edit / Apply remote BIOS settings");
        UiBrand.IconButton(editSetting,"\uE73E");
        editSetting.Click+=async(_,_)=>await EditSettingAsync();
        ToolTipService.SetShowOnDisabled(editSetting,true);
        SetId(editReason,"RemoteEditReason","Remote edit availability");
        var resultBody=new StackPanel();
        SetId(selectedDiagnostic,"SelectedAccessDiagnostic","Selected AD computer access diagnostics");
        SetId(resultDiagnostic,"RemoteReadDiagnostic","Last explicit remote BIOS diagnostic");
        resultBody.Children.Add(selectedDiagnostic);resultBody.Children.Add(resultDiagnostic);
        resultBody.Children.Add(new Expander{Header="Raw JSON",Content=report});
        // Fluent Expander templates may retain the measured content height
        // while collapsing. Explicitly exclude the diagnostic body from the
        // layout when closed so it cannot consume the BIOS table viewport.
        var diagnosticScroll=new ScrollViewer{Content=resultBody,MaxHeight=125,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed};
        details.Content=diagnosticScroll;
        details.Expanded+=(_,_)=>diagnosticScroll.Visibility=Visibility.Visible;
        details.Collapsed+=(_,_)=>diagnosticScroll.Visibility=Visibility.Collapsed;
        SetId(details,"RemoteDetails","Inventory details and diagnostics");
        var resultContainer=new Grid{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch};
        resultContainer.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        resultContainer.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        Grid.SetRow(details,1);resultContainer.Children.Add(details);resultContainer.Children.Add(remoteResult);
        Grid.SetRow(resultContainer,4);root.Children.Add(resultContainer);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,5,0,0)};
        var exportMenu=new Button{Content="Export...",Padding=new Thickness(9,4,9,4),Margin=new Thickness(4,0,0,0)};
        var menu=new ContextMenu();
        var copyItem=new MenuItem{Header="Copy JSON"};
        var saveItem=new MenuItem{Header="Save JSON..."};
        menu.Items.Add(copyItem);menu.Items.Add(saveItem);menu.Items.Add(captureProfileItem);exportMenu.ContextMenu=menu;
        captureProfileItem.ToolTip="Capture selected eligible settings from the last explicit remote BIOS read. No writes.";
        captureProfileItem.Click+=(_,_)=>ExportSmartProfile();
        exportMenu.Click+=(_,_)=>{menu.PlacementTarget=exportMenu;menu.IsOpen=true;};
        copyItem.Click+=(_,_)=>copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        saveItem.Click+=(_,_)=>export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        exportMenu.SetBinding(UIElement.IsEnabledProperty,new Binding(nameof(UIElement.IsEnabled)){Source=export});
        actions.Children.Add(editSetting);actions.Children.Add(exportMenu);actions.Children.Add(close);
        status.MaxHeight=42;status.TextTrimming=TextTrimming.CharacterEllipsis;
        status.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Text"){Source=status});
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(progress);
        footer.Children.Add(editReason);footer.Children.Add(actions);
        Grid.SetRow(footer,5);root.Children.Add(footer);Content=root;
        foreach(var input in new[]{controller,prefix,baseDn})
            input.TextChanged+=(_,_)=>{if(!updatingScope){ClearDirectory();Update();}};
        host.TextChanged+=(_,_)=>{
            if(!synchronizingSelection)CancelSelectionRead();
            if(!synchronizingSelection&&computers.SelectedItems.Count>0)
            {
                synchronizingSelection=true;
                try{computers.UnselectAll();}finally{synchronizingSelection=false;}
            }
            Update();
        };
        computers.SelectionChanged+=(_,_)=>{
            if(synchronizingSelection)return;
            synchronizingSelection=true;
            try
            {
                if(computers.SelectedItems.Count==1&&computers.SelectedItem is DirectoryComputerView row&&directory?.Domain is string domain&&
                    DirectoryAccess.Eligible(row.Computer,domain))
                    host.Text=row.DnsHostName;
                else host.Clear();
            }
            finally{synchronizingSelection=false;}
            Update();
            QueueSelectionRead();
        };
        filter.TextChanged+=(_,_)=>FilterChanged();
        foreach(var picker in new[]{osFilter,accountFilter,accessFilter,manufacturerFilter,activityFilter})picker.SelectionChanged+=(_,_)=>FilterChanged();
        previous.Click+=async(_,_)=>{if(previous.IsEnabled){page--;RenderPage();await AutoCheckAsync();}};
        next.Click+=async(_,_)=>{if(next.IsEnabled){page++;RenderPage();await AutoCheckAsync();}};
        pageInput.TextChanged+=(_,_)=>UpdatePageJump();
        pageGo.Click+=async(_,_)=>await GoToPageAsync();
        pageInput.KeyDown+=async(_,e)=>{
            if(e.Key!=System.Windows.Input.Key.Enter)return;
            e.Handled=true;await GoToPageAsync();
        };
        check.Click+=async(_,_)=>{
            if(Checking){checkCancellation?.Cancel();checkInfo.Text="Stopping queued checks; active WMI calls must return.";Update();return;}
            await CheckCurrentPageAsync(false);
        };
        checkMatching.Click+=async(_,_)=>await CheckMatchingAsync();
        session.Click+=async(_,_)=>{
            if(IsActive)return;
            var dialog=new RemoteDomainSessionWindow(){Owner=DialogOwner};
            if(dialog.ShowDialog()==true)
                await ReloadSessionAsync(dialog.ConnectedController);
        };
        discover.Click+=async(_,_)=>await DiscoverAsync();
        browse.Click+=async(_,_)=>await BrowseAsync();
        search.ToolTip="Refresh changed AD records. Hold Shift to reload all records.";
        search.Click+=async(_,_)=>{
            if(sessionReader&&System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift))
                listComputers=ActiveDirectoryInventory.CreateRosterReader();
            await SearchAsync();
        };
        scan.Click+=async(_,_)=>await ScanAsync();
        enterprise.Click+=(_,_)=>{
            if(busy||Checking||directory is not {Status:"Complete"} current)return;
            CancelSelectionRead();
            try
            {
                var targets=FilteredRoster().Where(row=>current.Domain is string domain&&DirectoryAccess.Eligible(row.Computer,domain))
                    .Select(row=>row.DnsHostName).ToArray();
                new EnterpriseInventoryWindow(current,prefix.Text.Trim(),targets){Owner=DialogOwner}.ShowDialog();
            }
            catch(Exception ex){status.Text="Inventory jobs: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        };
        firmware.Click+=(_,_)=>{
            if(busy||Checking)return;
            var targets=SelectedTargets();
            if(targets.Length>0)new FleetFirmwareWindow(targets){Owner=DialogOwner}.ShowDialog();
        };
        deployment.Click+=(_,_)=>{
            if(busy||Checking)return;
            var targets=SelectedTargets();
            if(targets.Length>0)new FleetDeploymentWindow(targets){Owner=DialogOwner}.ShowDialog();
        };
        copy.Click+=async(_,_)=>await CopyReportAsync();
        export.Click+=async(_,_)=>await ExportAsync();
        compliance.Click+=(_,_)=>{if(!busy&&!Checking)new FleetComplianceWindow(){Owner=DialogOwner}.ShowDialog();};
        close.Visibility=embedded?Visibility.Collapsed:Visibility.Visible;
        close.Click+=(_,_)=>DialogOwner.Close();
        status.Text="Select a computer to read BIOS automatically, or enter a name/IP and click Read BIOS.";
        if(autoLoad)
        {
            bool started=false;
            Loaded+=async(_,_)=>{if(started)return;started=true;await SearchAsync();};
        }
        Update();
    }

    internal async Task ReloadSessionAsync(string? dc)
    {
        if(IsActive||closed)return;
        if(sessionReader)listComputers=ActiveDirectoryInventory.CreateRosterReader();
        authenticatedContext=null;
        updatingScope=true;
        try{controller.Text=dc??"auto";baseDn.Clear();prefix.Clear();}
        finally{updatingScope=false;}
        sessionInfo.Text=RemoteDomainSession.Description;
        SessionChanged?.Invoke();
        await SearchAsync();
    }
    private void CancelSelectionRead(){selectionReadTimer.Stop();queuedReadTarget=null;}
    private void QueueSelectionRead()
    {
        CancelSelectionRead();
        if(closed||busy||!IsVisible||!IsEnabled||autoRead.IsChecked!=true||computers.SelectedItems.Count!=1)return;
        var selected=SelectedTargets();
        if(selected.Length!=1||!host.Text.Trim().Equals(selected[0],StringComparison.OrdinalIgnoreCase))return;
        queuedReadTarget=selected[0];selectionReadTimer.Start();
    }
    internal void Shutdown(){closed=true;CancelSelectionRead();checkCancellation?.Cancel();}
    internal void CancelQueuedChecks(){CancelSelectionRead();if(Checking)checkCancellation?.Cancel();}
    private static Button MakeButton(string text)=>new(){Content=text,Padding=new Thickness(10,4,10,4),
        Margin=new Thickness(5,0,0,4),MinHeight=28};
    private static void SetId(DependencyObject item,string id,string label)
    {
        System.Windows.Automation.AutomationProperties.SetAutomationId(item,id);
        System.Windows.Automation.AutomationProperties.SetName(item,label);
    }
    private static void AddField(Panel panel,string label,TextBox input)
    {
        panel.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap});
        input.Margin=new Thickness(0,2,0,5);
        System.Windows.Automation.AutomationProperties.SetName(input,label);
        panel.Children.Add(input);
    }
    private void Column(string title,string binding,double size)=>computers.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(binding),Width=new DataGridLength(size,DataGridLengthUnitType.Star)});
    private void Update()
    {
        bool idle=!busy&&!Checking;
        fields.IsEnabled=idle;
        computers.IsEnabled=!busy;
        host.IsEnabled=!busy;
        foreach(var control in new Control[]{filter,osFilter,accountFilter,accessFilter,manufacturerFilter,activityFilter})control.IsEnabled=!busy;
        autoCheck.IsEnabled=idle;autoRead.IsEnabled=!busy;
        bool validController=controller.Text.Trim().Equals("auto",StringComparison.OrdinalIgnoreCase)||
            DirectoryInventoryPolicy.ValidFqdn(controller.Text.Trim());
        discover.IsEnabled=browse.IsEnabled=idle&&validController;
        search.IsEnabled=idle&&validController&&(prefix.Text.Trim().Length==0||DirectoryInventoryPolicy.ValidPrefix(prefix.Text.Trim()));
        previous.IsEnabled=idle&&page>0;
        next.IsEnabled=idle&&page+1<PageCount;
        UpdatePageJump();
        check.IsEnabled=!busy&&(Checking?checkCancellation?.IsCancellationRequested==false:EligiblePage().Length>0);
        checkMatching.IsEnabled=idle&&directory is {Status:"Complete",Domain:not null}&&filteredCount>0;
        string checkLabel=Checking?"Stop check":"Check status";
        if(!Equals(System.Windows.Automation.AutomationProperties.GetName(check),checkLabel))
            UiBrand.IconButton(check,Checking?"\uE71A":"\uE9F9",checkLabel);
        string[] selected=SelectedTargets();
        bool multiple=computers.SelectedItems.Count>1;
        var readTargets=ReadTargets(selected,multiple);
        targetInfo.Text=multiple?$"{selected.Length} eligible selected computers. Click Read BIOS for batch inventory.":
            autoRead.IsChecked==true?"Select one computer to read BIOS; enter a name/IP for manual Read BIOS.":
            "Computer name / FQDN / IP address (manual entry or AD selection)";
        string label=multiple?$"Read BIOS ({selected.Length})":"Read BIOS";
        if(!Equals(System.Windows.Automation.AutomationProperties.GetName(scan),label)||scan.Content is string)
            UiBrand.IconButton(scan,"\uE9F9",label);
        scan.IsEnabled=!busy&&readTargets.Length>0&&(!Checking||readTargets.Length==1);
        parallelOptions.Visibility=multiple?Visibility.Visible:Visibility.Collapsed;
        degree.IsEnabled=idle;
        deployment.IsEnabled=firmware.IsEnabled=idle&&selected.Length>0;
        compliance.IsEnabled=idle;
        enterprise.IsEnabled=idle&&directory?.Status=="Complete";
        copy.IsEnabled=export.IsEnabled=!busy&&reportValue is not null;
        RefreshProfileExport();
        session.IsEnabled=idle;close.IsEnabled=!busy;progress.IsIndeterminate=busy||Checking;
        UpdateCounts();UpdateSelectedDiagnostic();
        if(lastActive!=IsActive){lastActive=IsActive;ActivityChanged?.Invoke();}
    }
    private string[] SelectedTargets()
    {
        if(directory?.Domain is not string domain||computers.SelectedItems.Count==0)return [];
        var rows=computers.SelectedItems.OfType<DirectoryComputerView>().ToArray();
        if(rows.Length!=computers.SelectedItems.Count||rows.Any(r=>!DirectoryAccess.Eligible(r.Computer,domain)))
            return [];
        return RemoteBatchInventory.Targets(rows.Select(r=>r.DnsHostName));
    }
    private string[] ReadTargets(string[] selected,bool multiple)
    {
        if(multiple)return selected;
        string target=host.Text.Trim();
        return ManualRemoteTarget.ValidInput(target)?[target]:[];
    }
    private DirectoryComputerView[] EligiblePage()=>directory?.Domain is string domain?
        pageRows.Where(row=>DirectoryAccess.Eligible(row.Computer,domain)).ToArray():[];
    private int PageCount=>filteredCount==0?0:(filteredCount-1)/DirectoryInventoryPolicy.RosterViewPageSize+1;
    private bool TryPage(out int index)
    {
        index=-1;
        if(!int.TryParse(pageInput.Text.Trim(),System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out int requested)||requested<1||requested>PageCount)return false;
        index=requested-1;
        return true;
    }
    private void UpdatePageJump()
    {
        pageInput.IsEnabled=!busy&&!Checking&&!closed&&PageCount>1;
        pageGo.IsEnabled=pageInput.IsEnabled&&TryPage(out int index)&&index!=page;
    }
    private async Task GoToPageAsync()
    {
        if(!pageGo.IsEnabled||busy||Checking||closed||!TryPage(out int destination)||destination==page)return;
        page=destination;RenderPage();await AutoCheckAsync();
    }
    private void FilterChanged(){page=0;RenderPage();}
    private DirectoryComputerView[] FilteredRoster()
    {
        string query=filter.Text,os=osFilter.SelectedItem as string??"All OS",
            account=accountFilter.SelectedItem as string??"All accounts",access=accessFilter.SelectedItem as string??"All statuses";
        string manufacturer=manufacturerFilter.SelectedItem as string??"All manufacturers",
            activity=activityFilter.SelectedItem as string??"All activity";
        // Reuse only static AD matches; live status, manufacturer and last-logon age
        // are evaluated again whenever a dynamic filter is active.
        var candidates=staticFilter.Get(roster,query,os,account);
        if(access=="All statuses"&&manufacturer=="All manufacturers"&&activity=="All activity")return candidates;
        var now=DateTimeOffset.UtcNow;
        return candidates.Where(row=>(access=="All statuses"||access==row.Access)&&
            DirectoryInventoryPolicy.MatchesActivity(row.Computer,activity,now)&&
            (manufacturer=="All manufacturers"||manufacturer==row.Manufacturer)).ToArray();
    }
    private void RenderPage()
    {
        CancelSelectionRead();
        var filtered=FilteredRoster();
        filteredCount=filtered.Length;
        page=Math.Clamp(page,0,Math.Max(0,PageCount-1));
        pageTotal.Text="of "+PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        pageInput.Text=PageCount==0?"":(page+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        pageRows=filtered.Skip(page*DirectoryInventoryPolicy.RosterViewPageSize).Take(DirectoryInventoryPolicy.RosterViewPageSize).ToArray();
        synchronizingSelection=true;
        try
        {
            var oldSelection=computers.SelectedItems.OfType<DirectoryComputerView>().ToArray();
            computers.ItemsSource=pageRows;
            foreach(var selected in oldSelection.Where(pageRows.Contains))
                if(!computers.SelectedItems.Contains(selected))computers.SelectedItems.Add(selected);
            if(oldSelection.Length>0&&computers.SelectedItems.Count==0)host.Clear();
            else if(computers.SelectedItems.Count==1&&computers.SelectedItem is DirectoryComputerView current&&
                directory?.Domain is string domain&&DirectoryAccess.Eligible(current.Computer,domain))host.Text=current.DnsHostName;
            else if(computers.SelectedItems.Count>1)host.Clear();
        }
        finally{synchronizingSelection=false;}
        Update();
    }
    private void UpdateSelectedDiagnostic()
    {
        var row=computers.SelectedItems.Count==1?computers.SelectedItem as DirectoryComputerView:null;
        selectedDiagnostic.Visibility=row is null?Visibility.Collapsed:Visibility.Visible;
        selectedDiagnostic.Text=row is null?"":row.DnsHostName+" | Selected AD account\n"+row.Detail;
    }
    private void UpdateCounts()
    {
        int count=roster.Length,first=filteredCount==0?0:page*DirectoryInventoryPolicy.RosterViewPageSize+1;
        int last=first==0?0:first+pageRows.Length-1;
        // Status callbacks and selection changes must not enumerate the complete AD roster.
        rosterInfo.Text=$"{count:N0} AD accounts{(directory?.Status=="Partial"?" (partial list)":"")} | {filteredCount:N0} matched | {first:N0}–{last:N0} shown | Online {accessCounts.Online:N0} | No access {accessCounts.NoAccess:N0} | No response {accessCounts.NoResponse:N0} | Not checked {accessCounts.NotChecked:N0}";
    }
    private void ClearDirectory()
    {
        directory=null;roster=[];staticFilter.Clear();accessCounts=default;page=0;ClearReport();
        synchronizingSelection=true;
        try{computers.ItemsSource=null;host.Clear();}
        finally{synchronizingSelection=false;}
        checkInfo.Text="";RenderPage();
    }
    private void SetResultPane(bool visible)
    {
        if(expandedSettings&&!visible)ToggleSettingsPane();
        remoteResult.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        resultSplitter.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        rosterHeight.MinHeight=visible?90:0;resultHeight.MinHeight=visible?100:0;
        rosterHeight.Height=new GridLength(1,GridUnitType.Star);
        resultHeight.Height=visible?new GridLength(1.15,GridUnitType.Star):GridLength.Auto;
        splitterHeight.Height=new GridLength(visible?7:0);
        details.IsExpanded=false;
    }
    private void ToggleSettingsPane()
    {
        if(remoteResult.Visibility!=Visibility.Visible&&!expandedSettings)return;
        if(!expandedSettings)
        {
            savedRosterHeight=rosterHeight.Height;savedResultHeight=resultHeight.Height;
            rosterHeight.MinHeight=0;rosterArea.Visibility=Visibility.Collapsed;
            rosterHeight.Height=new GridLength(0);splitterHeight.Height=new GridLength(0);
            resultSplitter.Visibility=Visibility.Collapsed;resultHeight.Height=new GridLength(1,GridUnitType.Star);
            details.IsExpanded=false;details.Visibility=Visibility.Collapsed;
            expandedSettings=true;expandSettings.Content="Restore computers";
        }
        else
        {
            rosterArea.Visibility=Visibility.Visible;rosterHeight.MinHeight=90;
            rosterHeight.Height=savedRosterHeight;resultHeight.Height=savedResultHeight;
            splitterHeight.Height=new GridLength(7);resultSplitter.Visibility=Visibility.Visible;
            details.Visibility=Visibility.Visible;
            expandedSettings=false;expandSettings.Content="Expand BIOS";
        }
    }
    private void ClearReport()
    {
        lastRemoteRequested=null;
        reportValue=null;report.Clear();remoteSettings.ItemsSource=null;remoteSummary.Text="";resultDiagnostic.Text="";
        SetResultPane(false);
    }
    private void Begin(string message){CancelSelectionRead();busy=true;ClearReport();status.Text=message;Update();}
    private void ShowReport(object value)
    {
        reportValue=value;
        if(value is RemoteInventoryReport remote)
        {
            SetResultPane(true);
            remoteSummary.Text=remote.Target+" | "+remote.Status+" | Remote inventory"+
                (remote.Inventory is Inventory snapshot?
                    $"\n{snapshot.Manufacturer} | {snapshot.Model} {snapshot.ProductName} | BIOS {snapshot.BiosVersion} | {snapshot.PasswordDescription} | {snapshot.Settings.Length} settings":"");
            resultDiagnostic.Text=(remote.Diagnostic?.Detail??"No layered evidence available. Review the returned status and raw report.")
                .Replace("Remote changes are not supported.","This read did not change settings. Use Edit / Apply for eligible settings.");
            remoteSettings.ItemsSource=remote.Inventory?.Settings;
            remoteSettings.Visibility=remote.Inventory?.Settings.Length>0?Visibility.Visible:Visibility.Collapsed;
        }
        else
        {
            remoteSettings.ItemsSource=null;SetResultPane(false);
        }
        report.Text=value is DirectoryInventoryReport list?
            JsonSerializer.Serialize(new{list.Status,list.Message,list.Controller,list.Domain,list.BaseDn,ComputerCount=list.Computers?.Length??0,
                Note="Copy or Export JSON for the full AD account list."},Codec.Json):
            JsonSerializer.Serialize(value,Codec.Json);
    }
    private async Task<DirectoryContextReport?> DiscoverContext()
    {
        if(busy||Checking)return null;
        string dc=controller.Text.Trim();
        Begin("Discovering and authenticating a domain controller...");
        try
        {
            var result=await Task.Run(()=>ActiveDirectoryInventory.Discover(dc));
            ShowReport(result);status.Text=result.Status+": "+result.Message;
            authenticatedContext=result.Status is "Complete" or "Partial"?result:null;
            return authenticatedContext;
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+RemoteWmiDiagnostics.SingleLine(ex.Message);return null;}
        finally{busy=false;Update();}
    }
    private async Task DiscoverAsync()
    {
        var context=await DiscoverContext();
        if(context?.Controller is not string dc)return;
        var dialog=new DirectoryControllerWindow(context){Owner=DialogOwner};
        if(dialog.ShowDialog()==true&&dialog.SelectedController is string selected)
        {
            controller.Text=selected;
            baseDn.Text=context.NamingContext??"";
            await SearchAsync();
        }
    }
    private async Task BrowseAsync()
    {
        var context=authenticatedContext?.Controller is string known&&
            known.Equals(controller.Text.Trim(),StringComparison.OrdinalIgnoreCase)?
            authenticatedContext:await DiscoverContext();
        if(context?.Controller is not string dc||context.NamingContext is not string nc)return;
        var dialog=new DirectoryOuWindow(dc,nc){Owner=DialogOwner};
        if(dialog.ShowDialog()==true&&dialog.SelectedDn is string dn)
        {
            controller.Text=dc;baseDn.Text=dn;
            await SearchAsync();
        }
    }
    private async Task SearchAsync()
    {
        if(!search.IsEnabled||busy||Checking||closed)return;
        string dc=controller.Text.Trim(),p=prefix.Text.Trim(),dn=baseDn.Text.Trim();
        Begin("Loading AD accounts with "+RemoteDomainSession.Description+"...");
        ClearDirectory();
        try
        {
            // Construct plain view models and derive initial counters off the WPF
            // dispatcher. Publish only the completed snapshot on the UI thread.
            var (result,prepared)=await Task.Run(()=>{
                var report=listComputers(dc,p,dn);
                return (report,PrepareDirectory(report));
            });
            if(result.Status is "Complete" or "Partial"&&result.Controller is string selected&&DirectoryInventoryPolicy.ValidFqdn(selected))
            {
                updatingScope=true;
                try{controller.Text=selected;}
                finally{updatingScope=false;}
            }
            PresentDirectory(result,prepared);
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{busy=false;Update();}
        await AutoCheckAsync();
    }
    private static (DirectoryComputerView[] Rows,RosterAccessCounts Counts) PrepareDirectory(DirectoryInventoryReport result)
    {
        var rows=(result.Computers??[]).Select(item=>new DirectoryComputerView(item,result.Domain)).ToArray();
        return (rows,RosterAccessCounts.From(rows.Select(row=>row.Access)));
    }
    internal void PresentDirectory(DirectoryInventoryReport result)=>PresentDirectory(result,PrepareDirectory(result));
    private void PresentDirectory(DirectoryInventoryReport result,(DirectoryComputerView[] Rows,RosterAccessCounts Counts) prepared)
    {
        directory=result;roster=prepared.Rows;
        staticFilter.Clear();
        accessCounts=prepared.Counts;
        page=0;ShowReport(result);status.Text=result.Status+": "+result.Message;
        checkInfo.Text="Status checks do not read BIOS settings; No response is not proof a computer is offline.";
        RenderPage();
    }
    private Task AutoCheckAsync()=>autoProbe&&autoCheck.IsChecked==true?CheckCurrentPageAsync(true):Task.CompletedTask;
    private Task CheckCurrentPageAsync(bool onlyUnchecked)
    {
        if(closed||busy||Checking)return Task.CompletedTask;
        return CheckRowsAsync(EligiblePage().Where(row=>!onlyUnchecked||row.Observation is null).ToArray(),false);
    }
    private Task CheckMatchingAsync()
    {
        if(closed||busy||Checking||directory is not {Status:"Complete",Domain:string domain})return Task.CompletedTask;
        var rows=FilteredRoster().Where(row=>DirectoryAccess.Eligible(row.Computer,domain)).ToArray();
        if(rows.Length==0){checkInfo.Text="No eligible AD accounts match the current filters.";return Task.CompletedTask;}
        return CheckRowsAsync(rows,true);
    }
    private async Task CheckRowsAsync(DirectoryComputerView[] rows,bool matching)
    {
        if(rows.Length==0)return;
        var byTarget=rows.ToDictionary(row=>row.DnsHostName,StringComparer.OrdinalIgnoreCase);
        using var cancellation=new CancellationTokenSource();
        checkCancellation=cancellation;
        int done=0;
        checkInfo.Text=$"Checking WMI access for {rows.Length:N0} computers {(matching?"matching at start":"on this page")} (no BIOS settings)...";
        Update();
        try
        {
            void Report(DirectoryAccessObservation observation)
            {
                if(Dispatcher.HasShutdownStarted||Dispatcher.HasShutdownFinished)return;
                Dispatcher.Invoke(()=>{
                    if(closed||checkCancellation!=cancellation||!byTarget.TryGetValue(observation.Target,out var row))return;
                    string previous=row.Access;
                    row.Observe(observation);
                    accessCounts=accessCounts.Change(previous,row.Access);
                    done++;
                    checkInfo.Text=$"Status checks {done}/{rows.Length}. No response may mean firewall, DNS, RPC or an offline computer.";
                    UpdateCounts();UpdateSelectedDiagnostic();
                });
            }
            var targets=rows.Select(r=>r.DnsHostName);
            bool authenticationStopped=false;
            if(matching)authenticationStopped=await checkScope(targets,Report,cancellation.Token);
            else await checkPage(targets,Report,cancellation.Token);
            if(!closed)checkInfo.Text=$"{(authenticationStopped?"Stopped: authentication issue":cancellation.IsCancellationRequested?"Stopped":"Finished")}: {done:N0}/{rows.Length:N0} checked. Online means identity and namespace opened, not verified BIOS read permission.";
        }
        catch(Exception){if(!closed)checkInfo.Text="Status check incomplete. Previously observed results retained.";}
        finally
        {
            checkCancellation=null;
            if(!closed)
            {
                if(!busy&&((accessFilter.SelectedItem as string)!="All statuses"||(manufacturerFilter.SelectedItem as string)!="All manufacturers"))RenderPage();
                Update();
            }
        }
    }
    private async Task ScanAsync()
    {
        CancelSelectionRead();
        if(!scan.IsEnabled||busy||closed)return;
        var targets=ReadTargets(SelectedTargets(),computers.SelectedItems.Count>1);
        if(targets.Length==0)return;
        if(targets.Length>1)
        {
            if(Checking)return;
            int parallel=degree.SelectedItem is int d?d:RemoteBatchInventory.DefaultParallelism;
            new RemoteBatchWindow(targets,parallel,true){Owner=DialogOwner}.ShowDialog();
            return;
        }
        string target=targets[0];
        if(Checking)
        {
            checkCancellation?.Cancel();
            checkInfo.Text="Priority BIOS read requested. Queued access checks stopped; active observations may finish.";
        }
        string? domainHint=directory?.Domain??authenticatedContext?.Domain??Environment.GetEnvironmentVariable("USERDNSDOMAIN");
        Begin("Resolving target and reading BIOS: "+target);
        try
        {
            var result=await Task.Run(()=>scanManual(target,domainHint));
            // A probe and a full read are different observations. Never mark
            // BIOS readable based on a namespace-only access check.
            if(result.Diagnostic is RemoteDiagnostic evidence&&DirectoryInventoryPolicy.ValidFqdn(result.Target))
                foreach(var row in roster.Where(r=>r.DnsHostName.Equals(result.Target,StringComparison.OrdinalIgnoreCase)))
                    row.RecordRead(evidence);
            lastRemoteRequested=target;
            ShowReport(result);status.Text=result.Status+": "+result.Message;
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally
        {
            busy=false;
            if(!closed&&!Checking&&((accessFilter.SelectedItem as string)!="All statuses"||(manufacturerFilter.SelectedItem as string)!="All manufacturers"))RenderPage();
            Update();
        }
    }
    private Setting[] SelectedCaptureCandidates()
    {
        if(busy||Checking||reportValue is not RemoteInventoryReport {Status:"Complete",Inventory:Inventory snapshot})return [];
        var eligible=SmartProfiles.CaptureCandidates(snapshot);
        return remoteSettings.SelectedItems.OfType<Setting>().Where(eligible.Contains).ToArray();
    }
    private string? EditBlockReason()
    {
        if(busy||Checking||closed)return "Wait for the current operation / access check to finish.";
        if(computers.SelectedItems.Count>1)return "Select one computer before editing BIOS.";
        if(reportValue is not RemoteInventoryReport remote)return "Read BIOS explicitly before editing.";
        if(lastRemoteRequested is null||!lastRemoteRequested.Equals(host.Text.Trim(),StringComparison.OrdinalIgnoreCase))
            return "Target changed. Read BIOS for this computer again.";
        if(remote.Status!="Complete"||remote.Inventory is not Inventory snapshot)return "Complete BIOS inventory required.";
        if(!DirectoryInventoryPolicy.ValidFqdn(remote.Target))return "Verified remote DNS identity required.";
        if(!WmiProvider.IsAdministrator())return "Run Lenovo BIOS Manager as administrator to enable Edit / Apply.";
        var capability=RemoteSettingEdit.Inspect(snapshot);
        if(!capability.Eligible)return capability.Detail;
        var rows=remoteSettings.SelectedItems.OfType<Setting>().ToArray();
        if(rows.Length==0)return "Select a supported BIOS setting.";
        foreach(var row in rows)
            if(RemoteSettingEdit.ReviewBlockReason(snapshot,row) is string reason)return row.Name+": "+reason;
        if(ProfileApplyPolicy.HasOverlappingSettings(rows.Select(s=>s.Name)))
            return "Select distinct supported settings; overlapping aliases are blocked.";
        return RemoteSettingBatch.CanReview(snapshot,rows)?null:"Selected settings cannot be reviewed.";
    }

    private bool CanEditSetting()=>EditBlockReason() is null;

    private void RefreshProfileExport()
    {
        captureProfileItem.IsEnabled=SelectedCaptureCandidates().Length>0;
        var reason=EditBlockReason();
        editSetting.IsEnabled=reason is null;
        editReason.Text=reason??"Ready to review firmware choices and confirm Apply.";
        editSetting.ToolTip=editReason.Text;
    }

    private async Task EditSettingAsync()
    {
        if(!CanEditSetting()||reportValue is not RemoteInventoryReport {Inventory:Inventory snapshot} remote)return;
        var names=remoteSettings.SelectedItems.OfType<Setting>().Select(s=>s.Name).ToArray();
        busy=true;Update();status.Text="Reading explicit firmware choices and validating the remote device...";
        try
        {
            using var editor=await Task.Run(()=>RemoteBiosInventory.OpenSettings(remote.Target,snapshot,names));
            var window=new RemoteSettingWindow(editor){Owner=DialogOwner};
            window.ShowDialog();
            if(editor.Attempted)
            {
                ClearReport();
                status.Text=(window.Result?.Status??"ReviewRequired")+": "+(window.Result?.Message??"Inspect remote state.")+
                    " Read BIOS explicitly to refresh.";
            }
            else status.Text="Remote edit closed; no write attempted.";
        }
        catch(Exception ex)
        {
            status.Text="Remote edit blocked: "+(ex is InvalidDataException or UnauthorizedAccessException?ex.Message:ex.GetType().Name);
        }
        finally{busy=false;Update();}
    }
    private void ExportSmartProfile()
    {
        if(reportValue is not RemoteInventoryReport {Status:"Complete",Inventory:Inventory snapshot} remote)return;
        var selected=remoteSettings.SelectedItems.OfType<Setting>().ToArray();
        var eligible=SelectedCaptureCandidates();
        if(eligible.Length==0)return;
        if(eligible.Length!=selected.Length){status.Text="Select only unambiguous settings permitted for profile capture.";return;}
        try
        {
            var profile=SmartProfiles.Capture(snapshot,"Reference BIOS profile",eligible.Select(s=>s.Name));
            var picker=new SaveFileDialog{Filter="Smart Profile (*.json)|*.json",AddExtension=true,
                FileName="BIOS-Profile-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json",OverwritePrompt=true};
            if(picker.ShowDialog(DialogOwner)!=true)return;
            SmartProfiles.Save(picker.FileName,profile);
            status.Text=$"Saved {eligible.Length} settings from {remote.Target}. Load this profile in Fleet actions. No firmware write performed.";
        }
        catch(Exception ex){status.Text="Profile not saved: "+ex.Message;}
    }
    private void StartReportOperation(string message)
    {
        // Keep the report and session fixed while the background worker runs.
        // Do not call Begin: it clears the report being exported.
        CancelSelectionRead();busy=true;status.Text=message;Update();
    }
    private void FinishReportOperation()
    {
        busy=false;
        if(closed)return;
        // An existing access check may have finished during serialization.
        if(!Checking&&((accessFilter.SelectedItem as string)!="All statuses"||(manufacturerFilter.SelectedItem as string)!="All manufacturers"))RenderPage();
        else Update();
    }
    private async Task CopyReportAsync()
    {
        var snapshot=reportValue;
        if(busy||closed||snapshot is null)return;
        StartReportOperation("Preparing JSON for clipboard...");
        try
        {
            string json=await Task.Run(()=>JsonSerializer.Serialize(snapshot,Codec.Json));
            if(!closed)
            {
                // WPF clipboard access stays on its STA dispatcher.
                Clipboard.SetText(json);
                status.Text="Report copied. Treat directory and BIOS inventory as internal data.";
            }
        }
        catch(Exception ex){if(!closed)status.Text="Copy not completed: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{FinishReportOperation();}
    }
    private async Task ExportAsync()
    {
        var snapshot=reportValue;
        if(busy||closed||snapshot is null)return;
        var picker=new SaveFileDialog{Title="Save JSON report (new file)",Filter="JSON report (*.json)|*.json",AddExtension=true,
            FileName="Lenovo-Inventory-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json",
            OverwritePrompt=true};
        if(picker.ShowDialog(DialogOwner)!=true)return;
        if(busy||closed||!ReferenceEquals(snapshot,reportValue))return;
        string path=picker.FileName;
        StartReportOperation("Saving JSON report...");
        try
        {
            await Task.Run(()=>JsonReportExport.WriteNew(path,snapshot));
            if(!closed)status.Text="Report saved. Treat directory and BIOS inventory as internal data.";
        }
        catch(Exception ex){if(!closed)status.Text="Export not completed: "+RemoteWmiDiagnostics.SingleLine(ex.Message);}
        finally{FinishReportOperation();}
    }
}


// Compatibility host for the existing diagnostic/test entry points. The main
// application embeds the same control instead of opening a second inventory window.
internal sealed class DirectoryInventoryWindow:Window
{
    private readonly DirectoryInventoryView view;
    public DirectoryInventoryWindow():this(RemoteDomainSession.Controller??"auto"){}
    internal DirectoryInventoryWindow(string dc):this(new DirectoryInventoryView(true,false,dc)){}
    internal DirectoryInventoryWindow(Func<string,string?,RemoteInventoryReport> scanManual):this(
        new DirectoryInventoryView(scanManual,(_,_,_)=>throw new InvalidOperationException("Unexpected directory read."),
            (_,_,_)=>throw new InvalidOperationException("Unexpected access check."),false)){}
    internal DirectoryInventoryWindow(Func<string,string?,RemoteInventoryReport> scanManual,
        Func<string,string,string?,DirectoryInventoryReport> listComputers,
        Func<IEnumerable<string>,Action<DirectoryAccessObservation>,CancellationToken,Task> checkPage,
        bool autoLoad,string initialController="auto"):this(new DirectoryInventoryView(scanManual,listComputers,checkPage,autoLoad,initialController)){}
    private DirectoryInventoryWindow(DirectoryInventoryView view)
    {
        this.view=view;Title="Remote / Active Directory — inventory";
        Width=1080;Height=760;MinWidth=640;MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        Content=view;
        Closing+=(_,e)=>{if(!view.CanClose)e.Cancel=true;};
        Closed+=(_,_)=>view.Shutdown();
    }
    internal void PresentDirectory(DirectoryInventoryReport result)=>view.PresentDirectory(result);
}
