using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LenovoBiosManager.Core;
using LenovoBiosManager.Gui;
using LenovoBiosManager.Windows;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("WPF requires Windows.");
        var app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        DialogLayout.Register();
        var now=DateTimeOffset.UtcNow;
        var inventory=new Inventory("LENOVO","12AB0001US","M3AKT19A",0,
            ["Lenovo_BiosSetting","Lenovo_GetBiosSelections","Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings"],
            [new("WakeOnLAN","Disable","WakeOnLAN,Disable"),new("BootOrder","USB,NVMe","BootOrder,USB,NVMe")],
            [],now){ProductName="Synthetic ThinkCentre",SystemFamily="ThinkCentre"};
        var candidate=new FirmwareCandidate("test-bios","M3AKT20A","2026-01-01",
            "https://download.lenovo.com/pccbbs/test/test.xml","https://download.lenovo.com/pccbbs/test/test.exe",
            null,"Higher revision (review)");
        var catalog=new FirmwareCatalogReport("ReviewCandidates","12AB","11","M3AKT19A",
            FirmwareCatalog.CatalogUri("12AB","11").AbsoluteUri,[candidate],[]);
        var context=new DirectoryContextReport("Complete","Synthetic directory context","dc.example.invalid",
            "example.invalid","DC=example,DC=invalid","Fixture",["dc.example.invalid"]);
        var boot=new FirmwareBootInventory("UEFI","Synthetic read-only fixture",[],null,null,null,null,[],[]);
        string[] devices=["qa.example.invalid","qb.example.invalid"];
        string folder=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // The first nine windows below have no startup native operations.
        // Other windows are constructed and measured without showing them;
        // in particular no initial main scan, password inspection, OU expansion
        // or live boot refresh is triggered.
        (Func<Window> Create,bool Show)[] factories=[
            (()=>new FirmwareDashboardWindow(),true),
            (()=>new PilotDashboardWindow(),true),
            (()=>new PilotAcceptanceWindow(),true),
            (()=>new RemoteDomainSessionWindow(),true),
            (()=>new BiosPasswordSessionWindow(allowRotation:true),true),
            (()=>new DirectoryOuWindow("dc.example.invalid","DC=example,DC=invalid",(_,_)=>throw new InvalidOperationException("Opening or selecting must not read AD.")),true),
            (()=>new ApplicationUpdateWindow(false),true),
            (()=>new DeploymentHealthWindow(),true),
            (()=>new FirmwareInfrastructureWindow(),true),
            (()=>new MainWindow(),false),
            (()=>new AuthenticatedSettingWindow(inventory,new("WakeOnLAN","Disable","Enable")),false),
            (()=>new BootInventoryWindow(boot),false),
            (()=>new ComparisonWindow(ProfileComparison.Compare(inventory,inventory)),false),
            (()=>new DirectoryControllerWindow(context),false),
            (()=>new DirectoryInventoryWindow(),false),
            (()=>new DirectoryOuWindow("dc.example.invalid","DC=example,DC=invalid"),false),
            (()=>new FirmwareCacheWindow("12AB","11",candidate),false),
            (()=>new FirmwareClientSetupWindow(),false),
            (()=>new FirmwareDownloadWindow(catalog),false),
            (()=>new FirmwareInstallerWindow(false),false),
            (()=>new FirmwareQueueWindow(),false),
            (()=>new FirmwareUpdateWindow(false),false),
            (()=>new FleetComplianceWindow(),false),
            (()=>new FleetDeploymentWindow(devices),false),
            (()=>new FleetFirmwareWindow(devices),false),
            (()=>new LiveWimBootWindow(null),false),
            (()=>new NetworkWimWindow(folder,false),false),
            (()=>new PasswordManagerWindow(),false),
            (()=>new RemoteBatchWindow(devices),false),
            (()=>new SmartProfileWindow(inventory,false),false),
            (()=>new WimPreparationWindow(),false),
            (()=>new WinPeIsoBuilderWindow("",folder),false)
        ];
        var acceptanceCase=PilotAcceptance.RequiredCases().First();
        var acceptanceEditor=new PilotAcceptanceItemEditor(acceptanceCase,new(acceptanceCase.Id,"NotTested",null,null,null,[]));
        Assert(acceptanceEditor.Build().Outcome=="NotTested","acceptance editor starts untested");
        acceptanceEditor.Outcome="Pass";acceptanceEditor.Tested="2026-01-01T12:00:00+02:00";
        acceptanceEditor.Environment="Synthetic";acceptanceEditor.Notes="Fixture only";acceptanceEditor.Digests=new string('A',64);
        Assert(acceptanceEditor.Build().TestedUtc?.Offset==TimeSpan.FromHours(2)&&
            acceptanceEditor.Build().EvidenceSha256.Length==1,"acceptance editor preserves actual offset and evidence digest");
        acceptanceEditor.Tested="2026-01-01 12:00";bool ambiguousDate=false;
        try{_=acceptanceEditor.Build();}catch(System.IO.InvalidDataException){ambiguousDate=true;}
        Assert(ambiguousDate,"acceptance editor rejects ambiguous local time");
        acceptanceEditor.Reset();
        Assert(acceptanceEditor.Build().Outcome=="NotTested"&&acceptanceEditor.Build().TestedUtc is null&&
            acceptanceEditor.Build().EvidenceSha256.Length==0,"explicit reset clears claims");
        int layouts=0,shown=0;
        try
        {
            foreach(string theme in new[]{"System","Light","Dark"})
            {
                App.ApplyTheme(theme);
#pragma warning disable WPF0001
                Assert(app.ThemeMode==(theme=="Dark"?ThemeMode.Dark:theme=="Light"?ThemeMode.Light:ThemeMode.System),"WPF theme "+theme);
#pragma warning restore WPF0001
                foreach(var factory in factories)
                {
                    var window=factory.Create();
                    try
                    {
                        string name=window.GetType().Name;
                        Assert(!string.IsNullOrWhiteSpace(window.Title)&&window.Content is FrameworkElement,name+" has title and content");
                        var root=(FrameworkElement)window.Content!;
                        if(window is MainWindow)
                        {
                            foreach(string key in new[]{"ScanButton","FirmwareButton","LocalComputerButton","DomainSessionButton",
                                "AppUpdateButton","PasswordButton","WimButton","BootButton",
                                "ProfileButton","CompareButton","ExportButton","ApplyButton"})
                                Assert(window.FindName(key) is Button,"main menu control "+key);
                            Assert(window.FindName("ApplyButton") is Button{IsEnabled:false},"no BIOS apply before inventory");
                            Assert(window.FindName("Navigation") is TabControl{Items.Count:6},"six-section main navigation");
                            Assert(window.FindName("DirectoryHost") is ContentControl{Content:DirectoryInventoryView},"directory workspace embedded");
                            Assert(window.FindName("DashboardHost") is ContentControl{Content:DashboardWorkspace},"dashboard workspace embedded");
                        }
                        foreach(var (w,h) in new[]{(1280d,800d),(960d,540d),(640d,480d)})
                        {
                            // Logical work-area constraints only, not a change of OS DPI.
                            var size=new Size(Math.Max(w,window.MinWidth),Math.Max(h,window.MinHeight));
                            window.Width=size.Width;window.Height=size.Height;
                            root.Measure(size);
                            root.Arrange(new Rect(size));
                            Assert(double.IsFinite(root.DesiredSize.Width)&&double.IsFinite(root.DesiredSize.Height)&&
                                root.RenderSize.Width>0&&root.RenderSize.Height>0,name+" "+theme+" finite WPF layout");
                            layouts++;
                        }
                        if(factory.Show)
                        {
                            window.ShowActivated=false;
                            window.ShowInTaskbar=false;
                            window.WindowStartupLocation=WindowStartupLocation.Manual;
                            window.Left=10;window.Top=10;window.Width=900;window.Height=640;
                            window.Show();
                            window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                            window.UpdateLayout();
                            Assert(new WindowInteropHelper(window).Handle!=IntPtr.Zero&&window.IsLoaded&&window.IsVisible,
                                name+" native window loaded "+theme);
                            Assert(window.Icon is not null&&window.Title.EndsWith(" | "+UiBrand.Version,StringComparison.Ordinal),
                                name+" shared application icon and version");
                            Assert(window.ActualWidth>0&&window.ActualHeight>0&&window.UseLayoutRounding,
                                name+" native monitor layout initialized");
                            // Render at the current native DPI and 192 DPI
                            // to exercise WPF rendering. This does not simulate
                            // PerMonitorV2 notifications or real 200% scaling.
                            foreach(double scale in new[]{1d,2d})
                            {
                                var bitmap=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(root.ActualWidth*scale)),
                                    Math.Max(1,(int)Math.Ceiling(root.ActualHeight*scale)),96*scale,96*scale,PixelFormats.Pbgra32);
                                bitmap.Render(root);
                                Assert(bitmap.PixelWidth>0&&bitmap.PixelHeight>0,name+" rendered at "+(96*scale)+" DPI");
                            }
                            shown++;
                        }
                    }
                    finally{window.Close();}
                }
            }
            App.ApplyTheme("System");
            // This console STA fixture does not call Application.Run. Install
            // the same dispatcher synchronization context that normal WPF
            // input callbacks have, so async event continuations return to the
            // owning UI thread instead of the thread pool.
            var previousContext=System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try{ExerciseStartupCredentials();ExerciseUnifiedWorkspace();ExerciseDashboardWorkspace();ExerciseSmartFirmwareUpdate();ExerciseGuidedApplicationUpdate();ExercisePublishedStartup();ExerciseDesktopSelection();ExerciseManualRemoteTarget();ExerciseAutomaticDirectoryRoster();ExercisePriorityRemoteRead();ExerciseBiosPasswordSession();ExerciseEnterpriseInventory();ExerciseAcceptanceEditor();}
            finally{System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);}
            Console.WriteLine($"PASS: {factories.Length} window types, {layouts} logical layout measurements, {shown} native window/theme opens. Local acceptance editor workflow tested separately; no firmware or deployment buttons clicked.");
        }
        finally{app.Shutdown();}
    }



    private static void ExerciseEnterpriseInventory()
    {
        string folder=Path.Combine(Path.GetTempPath(),"LBM-Enterprise-GUI-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var store=new EnterpriseInventoryStore(Path.Combine(folder,"Inventory.sqlite"));
        string owner=new('A',64),domain="example.invalid",scope="DC=example,DC=invalid";
        var accounts=Enumerable.Range(0,301).Select(i=>new DirectoryComputer($"pc{i:D4}",$"pc{i:D4}.{domain}",
            $"CN=pc{i:D4},{scope}","Windows 11",true){ObjectGuid=Guid.NewGuid()}).ToArray();
        var roster=new DirectoryInventoryReport("Complete","Fixture","dc.example.invalid",domain,scope,accounts);
        using var gate=new ManualResetEventSlim(false);
        using var pageEntered=new ManualResetEventSlim(false);
        using var pageRelease=new ManualResetEventSlim(false);
        int calls=0,round=0,blockPage=0;
        var window=new EnterpriseInventoryWindow(roster,"",accounts.Select(c=>c.DnsHostName).ToArray(),store,owner,
            (id,parallel,updates,token)=>{
                int attempt=Interlocked.Increment(ref round);
                return store.RunAsync(id,roster,"",owner,target=>{
                    Interlocked.Increment(ref calls);
                    if(attempt==1&&!gate.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Fixture gate");
                    if(attempt<=2&&target==accounts[^1].DnsHostName)return new("Unavailable","Fixture",target);
                    return new("Complete","Fixture",target,new Inventory("LENOVO","Fixture",target.Split('.')[0],0,[],[],[],DateTimeOffset.UtcNow));
                },parallel,updates,token);
            },(id,token)=>Task.FromResult(store.CreateRetry(id,roster,owner)),
            (id,offset,filter)=>{
                if(Interlocked.Exchange(ref blockPage,0)==1)
                {
                    pageEntered.Set();
                    if(!pageRelease.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Page fixture gate");
                }
                return store.ReadPage(id,owner,domain,scope,"",offset,100,filter);
            }){ShowActivated=false,ShowInTaskbar=false};
        IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T match)yield return match;
                foreach(var descendant in Descendants<T>(child))yield return descendant;
            }
        }
        T Find<T>(string id) where T:DependencyObject=>
            Descendants<T>(window).Single(e=>System.Windows.Automation.AutomationProperties.GetAutomationId(e)==id);
        try
        {
            window.Show();Pump();window.UpdateLayout();
            var create=Find<Button>("EnterpriseCreate");var start=Find<Button>("EnterpriseStart");
            var pause=Find<Button>("EnterprisePause");var progress=Find<ProgressBar>("EnterpriseProgress");
            var grid=Find<DataGrid>("EnterpriseResults");
            var retry=Find<Button>("EnterpriseRetry");
            var dashboard=Find<Button>("EnterpriseDashboard");
            var filter=Find<ComboBox>("EnterpriseFilter");
            WaitFor(()=>create.IsEnabled,"initial saved inventory list");
            Assert(create.IsEnabled&&!start.IsEnabled&&!retry.IsEnabled&&!dashboard.IsEnabled&&calls==0,"enterprise window starts with no LDAP or WMI call");
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>start.IsEnabled,"new persistent GUI inventory job");
            Assert(progress.Maximum==301&&grid.Items.Count==100&&calls==0,
                "enterprise GUI saves all filtered targets, renders one result page and does not scan automatically");
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>Volatile.Read(ref calls)>0&&pause.IsEnabled,"enterprise GUI starts read-only workers");
            pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));gate.Set();
            WaitFor(()=>start.IsEnabled,"enterprise GUI returns to paused state");
            var saved=store.List(owner,domain,scope,"").Single();
            Assert(saved.Processed>=1&&saved.Processed<=8&&saved.Pending>0&&progress.Value==saved.Processed,
                "enterprise GUI pauses active batch and displays committed checkpoint");
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>progress.Value==301&&filter.IsEnabled,"enterprise GUI resumes remaining targets");
            Assert(store.Get(saved.Id).Pending==0&&calls==301&&round==2,
                "enterprise GUI resume reads each committed target exactly once");
            var next=Find<Button>("EnterpriseNext");
            Interlocked.Exchange(ref blockPage,1);
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>pageEntered.IsSet,"background result page entered");
            Assert(!filter.IsEnabled&&!next.IsEnabled&&grid.Items.Count==0&&calls==301,
                "dispatcher remains responsive during blocked SQLite page; old results and navigation are unavailable");
            pageRelease.Set();
            WaitFor(()=>filter.IsEnabled&&grid.Items.Count==100,"second result page");
            Assert(grid.Items.Count==100&&((EnterpriseInventoryRow)grid.Items[0]).Target==accounts[100].DnsHostName,
                "enterprise result paging queries SQLite rather than binding entire fleet");
            pageRelease.Reset();pageEntered.Reset();Interlocked.Exchange(ref blockPage,1);
            filter.SelectedItem=EnterpriseInventoryFilter.Complete;
            WaitFor(()=>pageEntered.IsSet,"background filtered page entered");
            // Synthetic selection supersedes the blocked query before its result returns.
            filter.SelectedItem=EnterpriseInventoryFilter.Pending;
            pageRelease.Set();
            WaitFor(()=>filter.IsEnabled&&grid.Items.Count==0,"latest filter wins over stale result");
            Assert(grid.Items.Count==0&&!next.IsEnabled,"finished job pending filter has no rows or next page");
            filter.SelectedItem=EnterpriseInventoryFilter.Complete;WaitFor(()=>filter.IsEnabled&&grid.Items.Count==100,"complete results");
            Assert(grid.Items.Count==100&&((EnterpriseInventoryRow)grid.Items[0]).Target==accounts[0].DnsHostName&&next.IsEnabled,
                "result filter resets page and returns only matching persisted rows");
            filter.SelectedItem=EnterpriseInventoryFilter.Review;WaitFor(()=>filter.IsEnabled&&grid.Items.Count==1,"review results");
            Assert(grid.Items.Count==1&&!next.IsEnabled&&retry.IsEnabled&&
                ((EnterpriseInventoryRow)grid.Items[0]).Target==accounts[^1].DnsHostName,
                "review filter isolates the unavailable target");
            Assert(dashboard.IsEnabled,"dashboard available without selecting a result row");
            dashboard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            var report=window.OwnedWindows.OfType<EnterpriseFirmwareDashboardWindow>().Single();
            report.UpdateLayout();
            T ReportControl<T>(string name) where T:DependencyObject=>Descendants<T>(report)
                .Single(e=>System.Windows.Automation.AutomationProperties.GetAutomationId(e)=="FleetDashboard"+name);
            var groups=ReportControl<ComboBox>("Group");
            var stats=ReportControl<DataGrid>("Rows");
            var forward=ReportControl<Button>("Next");
            var back=ReportControl<Button>("Previous");
            WaitFor(()=>groups.IsEnabled&&stats.Items.Count==2,"job status groups");
            Assert(!forward.IsEnabled&&calls==301,"dashboard includes the entire job across result filters without remote reads");
            groups.SelectedItem=EnterpriseDashboardGroup.Firmware;
            WaitFor(()=>forward.IsEnabled&&stats.Items.Count==100,"firmware summary page");
            forward.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>back.IsEnabled&&stats.Items.Count==100,"second firmware page");
            groups.SelectedItem=EnterpriseDashboardGroup.Changes;
            WaitFor(()=>groups.IsEnabled&&stats.Items.Count==1,"firmware baseline summary");
            Assert(!back.IsEnabled&&!forward.IsEnabled&&calls==301,"switching views resets paging and uses saved data");
            report.Close();Pump();
            filter.SelectedItem=EnterpriseInventoryFilter.All;WaitFor(()=>filter.IsEnabled&&grid.Items.Count==100,"all results");
            Assert(grid.Items.Count==100&&next.IsEnabled,"all filter restores paged inventory");
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>start.IsEnabled&&progress.Maximum==1,"retry job created");
            var retryJob=store.List(owner,domain,scope,"").Single(j=>j.Id!=saved.Id);
            Assert(calls==301&&retryJob.Total==1&&retryJob.Pending==1&&!retry.IsEnabled&&store.Get(saved.Id).Other==1,
                "retry creates a fresh job without scanning or changing previous observations");
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>progress.Value==1&&filter.IsEnabled,"retry job finished");
            Assert(calls==302&&store.Get(retryJob.Id).Complete==1&&store.Get(saved.Id).Other==1&&!retry.IsEnabled,
                "retry reads only the unavailable computer and retains previous results");
            var history=Find<Button>("EnterpriseHistory");
            grid.SelectedItem=null;Pump();
            Assert(!history.IsEnabled,"history requires a selected stable AD identity");
            grid.SelectedItem=grid.Items[0];Pump();
            Assert(history.IsEnabled,"history is available for selected computer");
            history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            var historyWindow=window.OwnedWindows.OfType<EnterpriseBiosHistoryWindow>().Single();
            historyWindow.UpdateLayout();
            var historyRows=Descendants<DataGrid>(historyWindow).Single(e=>
                System.Windows.Automation.AutomationProperties.GetAutomationId(e)=="BiosHistoryRows");
            Assert(historyRows.Items.Count==2&&calls==302&&
                ((EnterpriseBiosObservation)historyRows.Items[0]).Status=="Complete"&&
                ((EnterpriseBiosObservation)historyRows.Items[1]).Status=="Unavailable",
                "history window shows previous and retry observations without additional network reads");
            historyWindow.Close();Pump();
            string currentOwner=owner;
            var offline=new SavedInventoryView(()=>EnterpriseInventoryStore.OpenReadOnly(Path.Combine(folder,"Inventory.sqlite")),()=>currentOwner);
            var viewer=new Window{Content=offline,ShowInTaskbar=false,ShowActivated=false,Width=860,Height=450};
            try
            {
                viewer.Show();Pump();viewer.UpdateLayout();
                var savedGrid=Descendants<DataGrid>(viewer).Single();
                var open=Descendants<Button>(viewer).Single(e=>System.Windows.Automation.AutomationProperties.GetAutomationId(e)=="SavedInventoryOpen");
                var refresh=Descendants<Button>(viewer).Single(e=>System.Windows.Automation.AutomationProperties.GetAutomationId(e)=="SavedInventoryRefresh");
                WaitFor(()=>savedGrid.Items.Count==2&&open.IsEnabled,"offline original and retry jobs");
                Assert(calls==302,"saved inventory opens without additional provider reads");
                currentOwner=new string('B',64);
                refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitFor(()=>refresh.IsEnabled&&savedGrid.Items.Count==0,"offline inventory clears previous operator");
                Assert(!open.IsEnabled&&calls==302,"no saved report is accessible under another identity");
            }
            finally{viewer.Close();Pump();}
        }
        finally
        {
            gate.Set();pageRelease.Set();Pump();window.Close();
            Directory.Delete(folder,true);
        }
    }

    private static void ExerciseUnifiedWorkspace()
    {
        int listReads=0,remoteReads=0,choiceReads=0;
        var directory=new DirectoryInventoryView((target,domain)=>{Interlocked.Increment(ref remoteReads);throw new Exception("unexpected remote read");},
            (_,_,_)=>{Interlocked.Increment(ref listReads);throw new Exception("unexpected AD read");},
            (_,_,_)=>throw new Exception("unexpected probe"),false,embedded:true);
        var row=new Setting("WakeOnLAN","Disable","WakeOnLAN,Disable");
        var other=new Setting("AfterPowerLoss","Off","AfterPowerLoss,Off");
        var inventory=new Inventory("LENOVO","Synthetic","TEST",0,
            ["Lenovo_BiosSetting","Lenovo_GetBiosSelections","Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings"],
            [row,other],[],DateTimeOffset.UtcNow){ProductName="ThinkCentre Test",SystemFamily="ThinkCentre"};
        var window=new MainWindow(directory,(_,name)=>{
            Interlocked.Increment(ref choiceReads);
            return name=="WakeOnLAN"?new ChoiceReport("Selection API",["Disable","Enable"],true,"Fixture"):
                new ChoiceReport("Selection API",["Off","On"],true,"Fixture");
        }){ShowActivated=false,ShowInTaskbar=false};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            var tabs=(TabControl)window.FindName("Navigation");
            var grid=(DataGrid)window.FindName("SettingsGrid");
            var choices=(ComboBox)window.FindName("Choices");
            var apply=(Button)window.FindName("ApplyButton");
            Assert(tabs.Items.Count==6&&ReferenceEquals(tabs.SelectedItem,window.FindName("ComputersTab"))&&
                window.FindName("AdvancedPanel") is null&&listReads==0&&remoteReads==0,
                "unified shell starts on Computers without network calls");
            foreach(var tab in tabs.Items.Cast<TabItem>())
            {
                tabs.SelectedItem=tab;Pump();window.UpdateLayout();
                Assert(tab.Content is FrameworkElement element&&element.ActualWidth>0&&element.ActualHeight>0,
                    "unified navigation content is visible: "+tab.Header);
            }
            tabs.SelectedItem=window.FindName("ComputersTab");
            ((Button)window.FindName("LocalComputerButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(ReferenceEquals(tabs.SelectedItem,window.FindName("BiosTab"))&&grid.Items.Count==0&&!apply.IsEnabled,
                "selecting local computer navigates without BIOS scan");
            window.PresentInventory(inventory);grid.SelectedItem=row;Pump();
            Assert(choices.IsEnabled&&choices.Items.Count==0&&choiceReads==0&&!apply.IsEnabled,
                "selecting API setting performs no query");
            choices.IsDropDownOpen=true;
            WaitFor(()=>choiceReads==1&&choices.IsEnabled&&choices.Items.Count==2,"open list fetches explicit choices");
            choices.IsDropDownOpen=false;
            Assert(choices.Items.Cast<string>().SequenceEqual(new[]{"Disable","Enable"})&&!apply.IsEnabled,"explicit choices with no auto-selected change");
            grid.SelectedItem=other;Pump();
            Assert(choiceReads==1&&choices.Items.Count==0,"new row selection does not query");
            choices.IsDropDownOpen=true;
            WaitFor(()=>choiceReads==2&&choices.IsEnabled&&choices.Items.Count==2,"second explicit choice query");
            choices.IsDropDownOpen=false;
            grid.SelectedItem=row;Pump();
            Assert(choices.Items.Cast<string>().SequenceEqual(new[]{"Disable","Enable"})&&choiceReads==2,
                "cached exact row choices restored without WMI");
            choices.IsDropDownOpen=true;Pump();choices.IsDropDownOpen=false;
            Assert(choiceReads==2,"opening cached list does not query again");
            window.PresentInventory(inventory with{CapturedAt=DateTimeOffset.UtcNow});grid.SelectedItem=row;Pump();
            Assert(choices.Items.Count==0&&choiceReads==2,"new inventory invalidates choices");
            choices.IsDropDownOpen=true;
            WaitFor(()=>choiceReads==3&&choices.IsEnabled&&choices.Items.Count==2,"fresh inventory retrieves choices again");
            choices.IsDropDownOpen=false;
            Assert(listReads==0&&remoteReads==0,"local navigation and cached choices never touch remote computers");
            Console.WriteLine("PASS: six-section unified shell, explicit local/remote separation and lazy firmware choice caching.");
        }
        finally{window.Close();}
    }

    private static void ExercisePriorityRemoteRead()
    {
        int reads=0;CancellationToken cancellation=default;
        bool checkStarted=false;
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setting=new Setting("WakeOnLAN","Disable","WakeOnLAN,Disable");
        var inventory=new Inventory("LENOVO","Synthetic","TEST",0,[],[setting],[],DateTimeOffset.UtcNow);
        var view=new DirectoryInventoryView((target,domain)=>{
            Interlocked.Increment(ref reads);return new RemoteInventoryReport("Complete","Fixture remote inventory",target,inventory)
            {Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){Target=RemoteCheck.Confirmed,WindowsWmi=RemoteCheck.Confirmed,
                Identity=RemoteCheck.Confirmed,Manufacturer=RemoteMaker.Lenovo,LenovoNamespace=RemoteCheck.Confirmed,BiosSettings=RemoteCheck.Confirmed}};
        },(_,_,_)=>throw new Exception("unexpected LDAP call"),(_,_,token)=>{
            cancellation=token;checkStarted=true;return held.Task;
        },false,embedded:true);
        var window=new MainWindow(view,null){ShowActivated=false,ShowInTaskbar=false,Width=1100,Height=780};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            var row=new DirectoryComputer("PC01","pc01.example.invalid","CN=PC01,DC=example,DC=invalid","Windows",true);
            view.PresentDirectory(new("Complete","Fixture",Domain:"example.invalid",Computers:[row]));
            IEnumerable<DependencyObject> Visuals(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T Find<T>(string id) where T:DependencyObject=>Visuals(window).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var check=Find<Button>("CheckRosterStatus");var host=Find<TextBox>("ManualComputerTarget");
            var read=Find<Button>("ReadRemoteBios");
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(checkStarted&&!cancellation.IsCancellationRequested&&view.IsActive,"access observation remains active");
            host.Text="pc01.example.invalid";Pump();
            Assert(read.IsEnabled&&reads==0,"explicit single-target read remains available during status check");
            read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>reads==1&&cancellation.IsCancellationRequested&&view.CanClose,"priority read cancels pending status checks");
            Pump();window.UpdateLayout();
            var remoteGrid=Find<DataGrid>("RemoteSettingsGrid");
            Assert(remoteGrid.IsReadOnly&&remoteGrid.Items.Count==1&&view.IsActive,"remote result is readable while remaining status query finishes");
            var details=Find<Expander>("RemoteDetails");
            details.IsExpanded=true;Pump();window.UpdateLayout();
            var diagnostic=Find<TextBlock>("RemoteReadDiagnostic");
            Assert(diagnostic.Text.Contains("BIOS: Readable")&&diagnostic.Text.Contains("Network reachability was not tested independently"),
                "structured explicit remote evidence does not infer independent reachability");
            var grid=Find<DataGrid>("DirectoryComputers");
            Assert(grid.Columns.Any(c=>Equals(c.Header,"Manufacturer"))&&grid.Items.Cast<DirectoryComputerView>().Single().Manufacturer=="Lenovo",
                "manufacturer column uses verified remote read evidence");
            Assert(grid.Items.Cast<DirectoryComputerView>().Single().Bios=="Readable"&&
                grid.Items.Cast<DirectoryComputerView>().Single().Observation is null,
                "explicit BIOS read and access observation retained separately");
            Assert(((DataGrid)window.FindName("SettingsGrid")).Items.Count==0&&!((Button)window.FindName("ApplyButton")).IsEnabled,
                "remote results never become local writable inventory");
            held.TrySetResult();
            WaitFor(()=>!view.IsActive,"in-flight access observation finishes");
            Assert(reads==1,"no automatic repeat of the BIOS read");
            var makerFilter=Find<ComboBox>("ManufacturerFilter");
            makerFilter.SelectedItem="Not Lenovo";Pump();
            Assert(grid.Items.Count==0,"manufacturer filter excludes verified Lenovo");
            makerFilter.SelectedItem="Lenovo";Pump();
            Assert(grid.Items.Count==1,"manufacturer filter includes verified Lenovo");
            makerFilter.SelectedItem="All manufacturers";Pump();
            var makerFixture=new DirectoryComputerView(row,"example.invalid");
            Assert(makerFixture.Manufacturer=="Not checked","unobserved manufacturer not guessed");
            makerFixture.Observe(new(row.DnsHostName,"Not Lenovo","Fixture",DateTimeOffset.UtcNow){
                Diagnostic=new RemoteDiagnostic(DateTimeOffset.UtcNow){Identity=RemoteCheck.Confirmed,Manufacturer=RemoteMaker.Other}});
            Assert(makerFixture.Manufacturer=="Not Lenovo","confirmed other manufacturer shown independently");
            makerFixture.Observe(new(row.DnsHostName,"No response","Fixture",DateTimeOffset.UtcNow.AddSeconds(1)));
            Assert(makerFixture.Manufacturer=="Unknown","failed fresh observation is not evidence of non-Lenovo");
            details.IsExpanded=false;Pump();window.UpdateLayout();
            var edit=Find<Button>("EditRemoteSetting");var expand=Find<Button>("ExpandRemoteSettings");
            Assert(edit.IsVisible&&edit.ActualHeight>0&&Find<GridSplitter>("RemoteSettingsSplitter").IsVisible&&
                double.IsPositiveInfinity(remoteGrid.MaxHeight),"remote edit action is outside scrolling diagnostics; BIOS grid has no fixed height cap");
            double before=remoteGrid.ActualHeight;
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();window.UpdateLayout();
            string LayoutChain(FrameworkElement element)
            {
                var chain=new List<string>();
                for(DependencyObject? current=element;current is FrameworkElement fe;current=VisualTreeHelper.GetParent(current))
                    chain.Add($"{fe.GetType().Name} {fe.ActualWidth:F0}x{fe.ActualHeight:F0} desired={fe.DesiredSize} aligned={fe.VerticalAlignment}");
                return string.Join(" / ",chain);
            }
            Assert(!grid.IsVisible&&remoteGrid.ActualHeight>before&&edit.IsVisible,
                $"expand BIOS frees computer roster space (before={before}, after={remoteGrid.ActualHeight}, rosterVisible={grid.IsVisible}, editVisible={edit.IsVisible}, window={window.ActualWidth}x{window.ActualHeight}); {LayoutChain(remoteGrid)}");
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();window.UpdateLayout();
            Assert(grid.IsVisible&&Find<GridSplitter>("RemoteSettingsSplitter").IsVisible,"restore split workspace");
            Assert(!edit.IsEnabled&&Find<TextBlock>("RemoteEditReason").Text.Length>0,"unsupported remote edit explains why");
            Console.WriteLine("PASS: priority single-device read, cancelled access queue and isolated read-only remote settings.");
        }
        finally{held.TrySetResult();Pump();window.Close();}
    }


    private static void ExerciseDashboardWorkspace()
    {
        string root=Path.Combine(Path.GetTempPath(),"LenovoDashboardFixture-"+Guid.NewGuid().ToString("N"));
        string firmware=Path.Combine(root,"firmware"),pilot=Path.Combine(root,"pilot");
        Directory.CreateDirectory(firmware);Directory.CreateDirectory(pilot);
        var directory=new DirectoryInventoryView((_,_)=>throw new Exception("Unexpected BIOS read"),
            (_,_,_)=>throw new Exception("Unexpected AD list"),(_,_,_)=>throw new Exception("Unexpected probe"),false,embedded:true);
        var window=new MainWindow(directory,null){ShowActivated=false,ShowInTaskbar=false,Width=1100,Height=780};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            var tabs=(TabControl)window.FindName("Navigation");
            var workspace=(DashboardWorkspace)((ContentControl)window.FindName("DashboardHost")).Content;
            Assert(workspace.Sections.Items.Count==5&&!workspace.IsActive&&!workspace.Firmware.AutoRefreshRunning,"unified reports idle before dashboard selection");
            tabs.SelectedItem=window.FindName("DashboardTab");Pump();window.UpdateLayout();
            IEnumerable<DependencyObject> Visuals(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T Find<T>(string id) where T:DependencyObject=>Visuals(window).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var path=Find<TextBox>("FirmwareReportFolder");
            var refresh=Find<Button>("ImportFirmwareReports");
            var summary=Find<TextBlock>("FirmwareReportSummary");
            var auto=Find<CheckBox>("FirmwareAutoRefresh");
            path.Text=firmware;Pump();
            Assert(refresh.IsEnabled&&summary.Text.Contains("No current"),"firmware folder requires explicit import");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>!workspace.IsActive&&summary.Text.Contains("0 computers"),"embedded firmware report import");
            auto.IsChecked=true;Pump();
            Assert(workspace.Firmware.AutoRefreshRunning,"explicit auto refresh enabled on visible firmware pane");
            workspace.Sections.SelectedIndex=1;Pump();window.UpdateLayout();
            Assert(!workspace.Firmware.AutoRefreshRunning,"hidden firmware pane stops timer");
            var pilotPath=Find<TextBox>("PilotReportFolder");
            var pilotRefresh=Find<Button>("ImportPilotReports");
            var pilotSummary=Find<TextBlock>("PilotReportSummary");
            pilotPath.Text=pilot;Pump();
            Assert(pilotSummary.Text.Contains("No imported reports")&&pilotRefresh.IsEnabled,"pilot source independent of firmware folder");
            pilotRefresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>!workspace.IsActive&&pilotSummary.Text.Contains("0 reports |"),"embedded pilot report import");
            workspace.Sections.SelectedIndex=2;Pump();window.UpdateLayout();
            Assert(workspace.Health.IsVisible&&!workspace.IsActive,"infrastructure checks are embedded and idle");
            workspace.Sections.SelectedIndex=3;Pump();window.UpdateLayout();
            Assert(workspace.Profiles.IsVisible&&!workspace.IsActive&&!Find<Button>("ImportProfileObservations").IsEnabled,"profile observations embedded and idle without inputs");
            workspace.Sections.SelectedIndex=0;Pump();
            Assert(workspace.Firmware.AutoRefreshRunning&&path.Text==firmware&&summary.Text.Contains("0 computers"),
                "switching tabs retains firmware source and imported snapshot");
            tabs.SelectedItem=window.FindName("ComputersTab");Pump();
            Assert(!workspace.Firmware.AutoRefreshRunning,"leaving Dashboard suspends auto refresh");
            Console.WriteLine("PASS: embedded firmware/pilot/infrastructure dashboard, separate report sources, retained snapshots and visibility-scoped refresh.");
        }
        finally{window.Close();Directory.Delete(root,true);}
    }


    private static void ExerciseSmartFirmwareUpdate()
    {
        string fileHash=new('A',64),signerHash=new('B',64),otherSigner=new('C',64);
        string folder=Path.Combine(Path.GetTempPath(),"SyntheticFirmwareReview");
        string package=Path.Combine(folder,"fixture.exe");
        var candidate=new FirmwareCandidate("fixture","M3AKT20A","2026-01-01",
            "https://download.lenovo.com/pccbbs/test/fixture.xml","https://download.lenovo.com/pccbbs/test/fixture.exe",
            "https://download.lenovo.com/pccbbs/test/fixture.txt","Higher revision (review)");
        var alternate=candidate with{Id="other",Version="M3AKT21A",InstallerUrl="https://download.lenovo.com/pccbbs/test/other.exe"};
        var catalog=new FirmwareCatalogReport("ReviewCandidates","12AB","11","M3AKT19A",
            FirmwareCatalog.CatalogUri("12AB","11").AbsoluteUri,[candidate],[]);
        string[] required=["Hardware","Power","BitLocker","Pending restart","UEFI","Windows boot manager"];
        var readiness=new FirmwareReadinessReport(DateTimeOffset.UtcNow,
            [..required.Select(n=>new FirmwareDiagnostic(n,"Observed","fixture")),new("Vendor prerequisites","Review","fixture")]);
        var signature=new FirmwareSignatureReport("TrustedSignature","fixture",package,fileHash,true,"0x00000000","Synthetic signer","fixture",signerHash);
        int checks=0,preflights=0,downloads=0,inspections=0,launches=0,confirmations=0;
        bool multiple=false,blocked=false,wrongSigner=false,reviewBlocked=false,confirm=false;
        var actions=new FirmwareUpdateActions(
            token=>{Interlocked.Increment(ref checks);return Task.FromResult(multiple?catalog with{Candidates=[candidate,alternate]}:catalog);},
            ()=>{Interlocked.Increment(ref preflights);return blocked?readiness with{Checks=[..readiness.Checks.Select(c=>c.Name=="Power"?c with{Status="Blocked"}:c)]}:readiness;},
            (id,hash,parent,selected,progress,token)=>{
                Interlocked.Increment(ref downloads);
                if(id!=candidate.Id||hash!=fileHash||parent!=folder)throw new InvalidOperationException("Unexpected selected package/pin/path");
                return Task.FromResult(new FirmwareDownloadResult("DownloadedForReview","Fixture",folder,package,candidate,
                    wrongSigner?signature with{CertificateSha256=otherSigner}:signature));
            },
            (path,hash,signer)=>{
                Interlocked.Increment(ref inspections);
                if(path!=folder||hash!=fileHash||signer!=signerHash)throw new InvalidOperationException("Review changed pinned input");
                return new FirmwareInstallReport(reviewBlocked?"Blocked":"ReviewBeforeLaunch","Fixture",package,candidate,signature,readiness);
            },
            (path,hash,signer,preview)=>{
                Interlocked.Increment(ref launches);
                if(path!=folder||hash!=fileHash||signer!=signerHash||preview.Candidate!=candidate)
                    throw new InvalidOperationException("Launch changed pinned review");
                // Synthetic test action: never start an actual process.
                return new FirmwareInstallReport("Blocked","Synthetic launch fixture; no process started");
            },()=>true,_=>{confirmations++;return confirm;});
        var window=new FirmwareUpdateWindow(true,actions){ShowActivated=false,ShowInTaskbar=false,Width=1000,Height=800};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            IEnumerable<DependencyObject> Visuals(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T Find<T>(string id) where T:DependencyObject=>Visuals(window).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var check=Find<Button>("SmartFirmwareCheck");var packages=Find<ComboBox>("SmartFirmwarePackage");
            var hash=Find<TextBox>("SmartFirmwareFileHash");var signer=Find<TextBox>("SmartFirmwareSignerHash");
            var parent=Find<TextBox>("SmartFirmwareParent");var prepare=Find<Button>("SmartFirmwarePrepare");
            var launch=Find<Button>("SmartFirmwareLaunch");var reviewed=Find<CheckBox>("SmartFirmwareReviewed");
            var reason=Find<TextBlock>("SmartFirmwareReason");var status=Find<TextBlock>("SmartFirmwareStatus");
            void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Pins(){hash.Text=fileHash;signer.Text=signerHash;parent.Text=folder;Pump();}
            void CheckAgain(int count)
            {
                Click(check);WaitFor(()=>checks==count&&preflights==count&&check.IsEnabled,"smart catalog and automatic preflight");
            }
            Assert(checks==0&&downloads==0&&!prepare.IsEnabled&&!launch.IsEnabled,"opening Smart BIOS Update never contacts hardware/catalog");
            multiple=true;CheckAgain(1);
            Assert(packages.Items.Count==2&&packages.SelectedItem is null&&!prepare.IsEnabled,"ambiguous package candidates require explicit selection");
            packages.SelectedIndex=0;Pins();
            Assert(prepare.IsEnabled&&!launch.IsEnabled,"independent pins and ready preflight permit preparation only");
            packages.SelectedIndex=1;Pump();
            Assert(hash.Text==""&&signer.Text==""&&!prepare.IsEnabled,"changing candidate invalidates both pins");
            multiple=false;blocked=true;CheckAgain(2);Pins();
            Assert(packages.SelectedIndex==0&&!prepare.IsEnabled&&reason.Text.Contains("Power")&&downloads==0,
                "single candidate preselected for review; blocked power prevents download/install workflow");
            blocked=false;CheckAgain(3);Pins();
            wrongSigner=true;Click(prepare);
            WaitFor(()=>downloads==1&&check.IsEnabled,"pinned download completed with wrong signer fixture");
            Assert(inspections==0&&!launch.IsEnabled&&!reviewed.IsEnabled&&status.Text.Contains("signer"),
                "wrong signer cannot enter installer review");
            wrongSigner=false;reviewBlocked=true;Click(prepare);
            WaitFor(()=>downloads==2&&inspections==1&&check.IsEnabled,"blocked fresh installer review");
            Assert(!launch.IsEnabled&&!reviewed.IsEnabled,"fresh review failure blocks launch even after trusted download");
            reviewBlocked=false;Click(prepare);
            WaitFor(()=>downloads==3&&inspections==2&&reviewed.IsEnabled,"automatic download plus fresh installer inspection");
            Assert(!launch.IsEnabled&&launches==0&&confirmations==0,"prepared package never launches automatically");
            reviewed.IsChecked=true;Pump();
            Assert(launch.IsEnabled,"explicit vendor prerequisites review enables final confirmation");
            signer.Text=otherSigner;Pump();
            Assert(!launch.IsEnabled&&reviewed.IsChecked!=true&&!reviewed.IsEnabled,"changing approved signer invalidates preparation");
            signer.Text=signerHash;Pump();Click(prepare);
            WaitFor(()=>downloads==4&&inspections==3&&reviewed.IsEnabled,"prepare after changed pin");
            reviewed.IsChecked=true;Pump();Click(launch);Pump();
            Assert(confirmations==1&&launches==0&&launch.IsEnabled,"declined final confirmation never calls installer");
            confirm=true;Click(launch);
            WaitFor(()=>launches==1&&window.LaunchAttempted&&!check.IsEnabled&&status.Text.Contains("Synthetic launch fixture"),
                "confirmed launch invokes only existing injected installer path");
            Assert(confirmations==2&&!launch.IsEnabled&&!prepare.IsEnabled&&!check.IsEnabled,"one-attempt guard remains after blocked/unknown launch");
            Console.WriteLine("PASS: Smart BIOS Update automated read-only preparation, candidate/pin invalidation, fresh review and explicit single launch fixture.");
        }
        finally{window.Close();}
    }


    private static void ExerciseGuidedApplicationUpdate()
    {
        string current="0.9.0-preview.1",next="1.0.0-preview.2",pin=new('A',64),wrong=new('B',64);
        string parent=Path.Combine(Path.GetTempPath(),"ApplicationUpdateFixture");
        string folder=Path.Combine(parent,"LenovoBIOSManager-"+next+"-win-x64");
        string name="LenovoBIOSManager-"+next+"-win-x64.zip",tag="v"+next;
        string zip=Path.Combine(parent,"UpdateArchive-fixture",name);
        var release=new ApplicationRelease(tag,next,true,"https://github.com/sgennadi/LenovoBIOSManager/releases/tag/"+tag,
            name,"https://github.com/sgennadi/LenovoBIOSManager/releases/download/"+tag+"/"+name,100,pin);
        var verified=new ApplicationPackageReport("VerifiedInstalledVersion",next,pin,[],folder);
        int checks=0,preparations=0,verifications=0,starts=0,confirmations=0;
        bool confirm=false,changed=false;
        var startupSignal=new TaskCompletionSource<ApplicationStartupResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var actions=new ApplicationUpdateActions(
            (installed,channel,token)=>{
                Interlocked.Increment(ref checks);
                if(installed!=current)throw new InvalidOperationException("Incorrect running version");
                return Task.FromResult(channel=="preview"?
                    new ApplicationUpdateReport("UpdateAvailable",current,channel,"Fixture release",release):
                    new ApplicationUpdateReport("NoNewerRelease",current,channel,"Fixture stable channel"));
            },
            (selected,installed,channel,hash,root,progress,token)=>{
                Interlocked.Increment(ref preparations);
                if(selected!=release||installed!=current||channel!="preview"||hash!=pin||root!=parent)
                    throw new InvalidOperationException("Preparation target or independent pin changed");
                return Task.FromResult(new ApplicationPreparedVersion(zip,root,verified));
            },
            (path,version,hash,root,token)=>{
                Interlocked.Increment(ref verifications);
                if(path!=zip||version!=next||hash!=pin||root!=parent)throw new InvalidOperationException("Verification target changed");
                return changed?verified with{PackageSha256=wrong}:verified;
            },
            ()=>true,(_,version)=>{confirmations++;return confirm&&version==next;},
            (executable,selected,token)=>{
                if(executable!=Path.Combine(folder,"GUI","LenovoBIOSManager.exe")||selected!=next)
                    throw new InvalidOperationException("Unexpected launch path or version");
                Interlocked.Increment(ref starts); // fixture only, no process
                return startupSignal.Task;
            });
        var window=new ApplicationUpdateWindow(true,true,current,actions){ShowActivated=false,ShowInTaskbar=false,Width=900,Height=780};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            IEnumerable<DependencyObject> Visuals(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T Find<T>(string id) where T:DependencyObject=>Visuals(window).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var channel=Find<ComboBox>("ApplicationUpdateChannel");var check=Find<Button>("ApplicationUpdateCheck");
            var digest=Find<TextBox>("ApplicationUpdatePin");var root=Find<TextBox>("ApplicationUpdateParent");
            var prepare=Find<Button>("ApplicationUpdatePrepare");var restart=Find<Button>("ApplicationUpdateRestart");
            var releaseInfo=Find<TextBlock>("ApplicationUpdateRelease");var status=Find<TextBlock>("ApplicationUpdateStatus");
            void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void SetPins(){digest.Text=pin;root.Text=parent;Pump();}
            WaitFor(()=>checks==1&&check.IsEnabled,"explicit Updates window automatically checks current preview channel");
            Assert((string)channel.SelectedItem=="preview"&&releaseInfo.Text.Contains(next)&&digest.Text==""&&!prepare.IsEnabled,
                "published digest is metadata, never auto-filled as trusted approval");
            root.Text=parent;digest.Text=wrong;Pump();
            Assert(!prepare.IsEnabled&&preparations==0,"conflicting independent pin blocks guided download");
            SetPins();Assert(prepare.IsEnabled&&!restart.IsEnabled,"pinned release can be prepared only");
            Click(prepare);
            WaitFor(()=>preparations==1&&restart.IsEnabled,"prepare verified side-by-side version");
            Assert(starts==0&&verifications==0,"preparation never starts application");
            root.Text=parent+"-other";Pump();
            Assert(!restart.IsEnabled,"destination change invalidates prepared version");
            root.Text=parent;channel.SelectedItem="stable";Pump();
            Assert(!restart.IsEnabled&&digest.Text==""&&!prepare.IsEnabled,"channel change clears release and pin");
            Click(check);WaitFor(()=>checks==2&&check.IsEnabled,"stable channel fixture");
            Assert(!prepare.IsEnabled&&releaseInfo.Text.Contains("NoNewerRelease"),"no newer release blocks preparation");
            channel.SelectedItem="preview";Pump();Click(check);
            WaitFor(()=>checks==3&&check.IsEnabled,"return to preview channel");
            SetPins();Click(prepare);WaitFor(()=>preparations==2&&restart.IsEnabled,"reprepare selected release");
            Click(restart);Pump();
            Assert(confirmations==1&&starts==0&&verifications==0,"declined switch never verifies or launches");
            confirm=true;changed=true;Click(restart);
            WaitFor(()=>verifications==1&&check.IsEnabled,"fresh installed verification fixture changed");
            Assert(starts==0&&!restart.IsEnabled&&status.Text.Contains("verification failed"),
                "changed installed tree cannot launch");
            changed=false;Click(prepare);WaitFor(()=>preparations==3&&restart.IsEnabled,"prepare after verification failure");
            Click(restart);WaitFor(()=>starts==1&&window.LaunchAttempted,"verified launch waits for readiness");
            Assert(window.IsVisible&&!window.VersionStarted&&!check.IsEnabled&&!restart.IsEnabled,
                "old update window remains open while child startup is unconfirmed");
            startupSignal.SetResult(new("Ready","Synthetic ready window",42));
            WaitFor(()=>window.VersionStarted,"confirmed responsive startup fixture");
            Assert(starts==1&&verifications==2&&confirmations==3,"exactly one confirmed process start after fresh verification");
            Console.WriteLine("PASS: guided application update, automatic preview discovery, independent pin, side-by-side preparation and explicit verified switch.");
        }
        finally{if(window.IsLoaded)window.Close();}
        // Repeat with a failed startup outcome. No real process is started here.
        var failure=new ApplicationUpdateWindow(true,true,current,actions with{
            Start=(_,_,_)=>Task.FromResult(new ApplicationStartupResult("Exited","Synthetic startup failure; current version retained.",43,1))
        }){ShowActivated=false,ShowInTaskbar=false,Width=900,Height=780};
        try
        {
            failure.Show();Pump();failure.UpdateLayout();
            IEnumerable<DependencyObject> Children(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Children(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T FindFailure<T>(string id) where T:DependencyObject=>Children(failure).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var check=FindFailure<Button>("ApplicationUpdateCheck");
            var prepare=FindFailure<Button>("ApplicationUpdatePrepare");
            var launch=FindFailure<Button>("ApplicationUpdateRestart");
            var status=FindFailure<TextBlock>("ApplicationUpdateStatus");
            WaitFor(()=>check.IsEnabled,"failed startup fixture release check");
            FindFailure<TextBox>("ApplicationUpdatePin").Text=pin;
            FindFailure<TextBox>("ApplicationUpdateParent").Text=parent;
            Pump();prepare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>launch.IsEnabled,"failed startup fixture prepared");
            launch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>failure.LaunchAttempted&&status.Text.Contains("Synthetic startup failure"),"failed startup result");
            Assert(failure.IsVisible&&!failure.VersionStarted&&!launch.IsEnabled&&!check.IsEnabled,
                "failed launch preserves current window and blocks automatic retry");
        }
        finally{if(failure.IsLoaded)failure.Close();}
    }

    private static void ExerciseStartupCredentials()
    {
        if(!SystemParameters.HighContrast)
        {
            App.ApplyTheme("Light");
            Assert(Application.Current.TryFindResource("DataGridRowSelectedBackgroundThemeBrush") is SolidColorBrush light&&
                light.Color==AccentPalette.SelectionColor&&
                Application.Current.TryFindResource("CheckBoxCheckBackgroundFillChecked") is SolidColorBrush check&&
                check.Color==AccentPalette.SelectionColor,"light grid and checkbox selection use fixed blue-gray");
            App.ApplyTheme("Dark");
            Assert(Application.Current.TryFindResource("DataGridRowSelectedBackgroundThemeBrush") is SolidColorBrush dark&&
                dark.Color==AccentPalette.SelectionColor,"dark selection remains fixed blue-gray");
        }
        int connects=0,saves=0,lists=0;
        var directory=new DirectoryInventoryView((_,_)=>throw new Exception("Unexpected read"),
            (_,_,_)=>{lists++;return new DirectoryInventoryReport("Complete","Fixture",Domain:"example.invalid",Computers:[]);},
            (_,_,_)=>Task.CompletedTask,false,embedded:true);
        var window=new MainWindow(directory,null){ShowActivated=false,ShowInTaskbar=false,Width=900,Height=700};
        StartupCredentialsView View()=>new((d,u,p,dc)=>{
            connects++;
            Assert(d=="example.invalid"&&u=="fixture"&&p.Length==9&&dc=="auto","explicit separate AD credentials");
            return Task.FromResult("dc.example.invalid");
        },p=>{saves++;Assert(p.Length==10,"separate masked global SVP");});
        IEnumerable<DependencyObject> Children(DependencyObject node)
        {
            yield return node;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Children(VisualTreeHelper.GetChild(node,i)))yield return child;
        }
        T Find<T>(string id) where T:DependencyObject=>Children(window).OfType<T>()
            .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
        void Click(string id)=>Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            window.ShowStartupCredentials(View());window.Show();Pump();window.UpdateLayout();
            var workspace=(FrameworkElement)window.FindName("Workspace");
            Assert(!workspace.IsVisible&&connects==0&&saves==0&&lists==0,"startup prompts before opening workspace without contacting AD or BIOS");
            Click("StartupSkip");Pump();
            Assert(workspace.IsVisible&&connects==0&&saves==0&&lists==0,"skip opens workspace without credentials");
            window.ShowStartupCredentials(View());Pump();window.UpdateLayout();
            Find<CheckBox>("StartupUseAd").IsChecked=false;
            Find<PasswordBox>("StartupSvp").Password="FixtureSV1";
            Pump();Click("StartupContinue");Pump();
            Assert(workspace.IsVisible&&saves==1&&connects==0&&lists==0,"BIOS-only startup independently skips AD");
            window.ShowStartupCredentials(View());Pump();window.UpdateLayout();
            Find<TextBox>("StartupDomain").Text="example.invalid";Find<TextBox>("StartupUser").Text="fixture";
            Find<PasswordBox>("StartupDomainPassword").Password="FixtureAD";
            Find<CheckBox>("StartupUseSvp").IsChecked=false;Pump();Click("StartupContinue");
            WaitFor(()=>workspace.IsVisible&&lists==1&&!directory.IsActive,"AD-only startup loads authenticated roster");
            Assert(connects==1&&saves==1,"AD-only startup skips BIOS password");
        }
        finally{window.Close();App.ApplyTheme("System");}
    }

    private static void ExercisePublishedStartup()
    {
        // Actual packaged GUI on the disposable Windows CI runner. Startup
        // itself must not scan BIOS, query AD, or perform any firmware action.
        string executable=Path.GetFullPath(Path.Combine("out","GUI","LenovoBIOSManager.exe"));
        string version=ApplicationUpdates.CurrentVersion(typeof(MainWindow).Assembly);
        if(!File.Exists(executable))throw new FileNotFoundException("Published GUI fixture missing.",executable);
        using var child=Process.Start(new ProcessStartInfo(executable){UseShellExecute=false,
            WorkingDirectory=Path.GetDirectoryName(executable)!})??throw new InvalidOperationException("GUI process not started.");
        try
        {
            var observed=Task.Run(()=>ApplicationStartupMonitor.ObserveAsync(child,version,TimeSpan.FromSeconds(25))).GetAwaiter().GetResult();
            Assert(observed.Ready&&observed.ProcessId==child.Id,"published GUI produces responsive expected-version main window: "+observed.Status);
            string wrongVersion=version=="9.9.9"?"9.9.8":"9.9.9";
            var wrong=Task.Run(()=>ApplicationStartupMonitor.ObserveAsync(child,wrongVersion,TimeSpan.FromSeconds(1))).GetAwaiter().GetResult();
            Assert(wrong.Status=="TimedOut","unrelated expected version cannot pass readiness");
            child.CloseMainWindow();
            if(!child.WaitForExit(5000))throw new InvalidOperationException("Published GUI fixture did not close normally.");
            var exited=ApplicationStartupMonitor.ObserveAsync(child,version,TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
            Assert(exited.Status=="Exited","exited child cannot pass startup observation");
        }
        finally
        {
            // Test-only cleanup of this exclusively created fixture process.
            if(!child.HasExited){child.Kill();child.WaitForExit(5000);}
        }
    }

    private static void ExerciseDesktopSelection()
    {
        var row=Codec.ParseSetting("WakeonLAN,Disabled;[Optional:Automatic,Disabled,Primary]")!;
        var other=Codec.ParseSetting("SecureBoot,Enabled;[Optional:Enabled,Disabled]")!;
        var inventory=new Inventory("LENOVO","Synthetic desktop","TEST",2,
            ["Lenovo_BiosSetting","Lenovo_BiosPasswordSettings","Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_WmiOpcodeInterface"],
            [row,other],[],DateTimeOffset.UtcNow){ProductName="ThinkCentre M70t Gen 5 (synthetic)",SystemFamily="ThinkCentre"};
        var window=new MainWindow(){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Left=10,Top=10,Width=960,Height=700};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            var grid=(DataGrid)window.FindName("SettingsGrid");
            var choices=(ComboBox)window.FindName("Choices");
            var apply=(Button)window.FindName("ApplyButton");
            var reason=(TextBlock)window.FindName("ApplyReason");
            Assert(grid.Items.Count==0&&!apply.IsEnabled,"local window starts without reading BIOS");
            window.PresentInventory(inventory);
            grid.SelectedItem=row;Pump();
            Assert(window.FindName("ReadChoicesButton") is null&&choices.IsEnabled&&choices.Items.Cast<string>().SequenceEqual(new[]{"Automatic","Disabled","Primary"}),
                "desktop selection uses embedded choices without Read choices");
            Assert(choices.SelectedItem is null&&!apply.IsEnabled,"explicit new value required");
            choices.SelectedItem="Automatic";Pump();
            bool elevated=LenovoBiosManager.Windows.WmiProvider.IsAdministrator();
            Assert(apply.IsEnabled==elevated,"desktop Apply reflects local elevation");
            choices.SelectedItem="Disabled";Pump();
            Assert(!apply.IsEnabled,"desktop unchanged value cannot apply");
            grid.SelectedItem=other;Pump();
            Assert(choices.SelectedItem is null&&choices.Items.Cast<string>().SequenceEqual(new[]{"Enabled","Disabled"})&&!apply.IsEnabled,
                "selecting another row clears old choice");
            choices.SelectedItem="Disabled";Pump();
            Assert(!apply.IsEnabled&&reason.Text.Contains("permitted write list"),"read-only security row explains block");
            grid.SelectedItems.Add(row);Pump();
            Assert(!apply.IsEnabled&&!choices.IsEnabled,"local batch blocks mixed security and eligible selection");
            var secondEligible=Codec.ParseSetting("AfterPowerLoss,Off;[Optional:Off,On,Last State]")!;
            window.PresentInventory(inventory with{Settings=[row,secondEligible]});
            grid.SelectedItems.Add(row);grid.SelectedItems.Add(secondEligible);Pump();
            Assert(grid.SelectedItems.Count==2&&!choices.IsEnabled&&apply.IsEnabled==elevated,
                "local multi-select enables explicit batch review without reading firmware");

            Console.WriteLine("PASS: native desktop selection workflow; no BIOS reads or writes requested.");
        }
        finally{window.Close();}
    }



    private static void ExerciseManualRemoteTarget()
    {
        int reads=0;
        string? actual=null;
        var window=new DirectoryInventoryWindow((target,domain)=>{
            reads++;actual=target;
            return new RemoteInventoryReport("Unavailable","Synthetic remote fixture",target);
        }){ShowActivated=false,ShowInTaskbar=false};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            IEnumerable<DependencyObject> Visuals(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T Find<T>(string id) where T:DependencyObject=>Visuals(window).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var host=Find<TextBox>("ManualComputerTarget");
            var read=Find<Button>("ReadRemoteBios");
            var grid=Find<DataGrid>("DirectoryComputers");
            Assert(!read.IsEnabled&&reads==0,"manual remote screen starts idle");
            foreach(string target in new[]{"PC01","pc01.example.invalid","192.0.2.10","2001:db8::10"})
            {
                host.Text=target;Pump();
                Assert(read.IsEnabled&&reads==0,"manual target editable without lookup "+target);
            }
            host.Text="192.0.2.0/24";Pump();
            Assert(!read.IsEnabled&&reads==0,"manual subnet blocked");
            var rows=new[]{new DirectoryComputer("PC01","pc01.example.invalid","CN=PC01,DC=example,DC=invalid","Windows",true),
                new DirectoryComputer("PC02","pc02.example.invalid","CN=PC02,DC=example,DC=invalid","Windows",true)};
            window.PresentDirectory(new DirectoryInventoryReport("Complete","Synthetic directory",Domain:"example.invalid",Computers:rows));
            var autoRead=Find<CheckBox>("AutoReadBios");
            Assert(autoRead.IsChecked==true,"automatic single-computer read enabled by default");
            autoRead.IsChecked=false;
            grid.SelectedItem=grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Computer==rows[0]);Pump();
            Assert(host.Text=="pc01.example.invalid"&&reads==0&&read.IsEnabled,"AD selection fills target in manual mode");
            grid.SelectedItems.Add(grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Computer==rows[1]));Pump();
            Assert(grid.SelectedItems.Count==2&&host.IsEnabled&&reads==0,"multi-selection leaves manual entry available");
            host.Text="192.0.2.10";Pump();
            Assert(grid.SelectedItems.Count==0&&host.Text=="192.0.2.10"&&read.IsEnabled&&reads==0,
                "manual target clears stale fleet selection without reading");
            read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>reads==1&&read.IsEnabled,"explicit manual read completed");
            Assert(actual=="192.0.2.10"&&reads==1,"manual Read BIOS sends exactly one explicit target");
            autoRead.IsChecked=true;Pump();
            grid.SelectedItem=grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Computer==rows[0]);
            grid.SelectedItem=grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Computer==rows[1]);Pump();
            WaitFor(()=>reads==2&&read.IsEnabled,"automatic read after rapid selection");
            Assert(actual=="pc02.example.invalid","only the final selected computer read automatically");
            grid.UnselectAll();Pump();
            grid.SelectedItem=grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Computer==rows[0]);
            grid.SelectedItems.Add(grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Computer==rows[1]));
            autoRead.IsChecked=false;Pump();
            Assert(reads==2&&grid.SelectedItems.Count==2,"multi-selection cancels queued automatic single read");
            Console.WriteLine("PASS: native manual remote input and AD selection workflow with no real network operations.");
        }
        finally{window.Close();}
    }


    private static void ExerciseAutomaticDirectoryRoster()
    {
        var rows=Enumerable.Range(1,53).Select(i=>new DirectoryComputer($"PC{i:00}",$"pc{i:00}.example.invalid",
            $"CN=PC{i:00},OU=Lab,DC=example,DC=invalid",i%2==0?"Windows 10":"Windows 11",i!=4)).ToArray();
        int loads=0,reads=0;
        var probes=new System.Collections.Concurrent.ConcurrentBag<string>();
        var window=new DirectoryInventoryWindow((target,domain)=>{Interlocked.Increment(ref reads);throw new Exception("BIOS must not read automatically");},
            (dc,prefix,dn)=>{
                Interlocked.Increment(ref loads);
                if(dc!="dc.example.invalid"||prefix!="")throw new InvalidOperationException("unexpected directory scope");
                return new("Complete","Synthetic paged roster",dc,"example.invalid","DC=example,DC=invalid",rows);
            },(targets,report,token)=>DirectoryAccess.CheckPageAsync(targets,target=>{
                probes.Add(target);
                return new(target,target=="pc02.example.invalid"?"No access":target=="pc03.example.invalid"?"No response":"Online",
                    "Synthetic access-only observation",DateTimeOffset.UtcNow);
            },report,token),true,"dc.example.invalid"){ShowActivated=false,ShowInTaskbar=false,Width=1100,Height=780};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            IEnumerable<DependencyObject> Visuals(DependencyObject node)
            {
                yield return node;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
            }
            T Find<T>(string id) where T:DependencyObject=>Visuals(window).OfType<T>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetAutomationId(x)==id);
            var refresh=Find<Button>("RefreshDirectory");var grid=Find<DataGrid>("DirectoryComputers");
            var search=Find<TextBox>("RosterFilter");var os=Find<ComboBox>("OsFilter");
            var account=Find<ComboBox>("AccountFilter");var access=Find<ComboBox>("AccessFilter");
            var next=Find<Button>("NextRosterPage");var previous=Find<Button>("PreviousRosterPage");
            var check=Find<Button>("CheckRosterStatus");var auto=Find<CheckBox>("AutoCheckPage");
            var read=Find<Button>("ReadRemoteBios");
            WaitFor(()=>loads==1&&probes.Count==49&&refresh.IsEnabled,"automatic AD list and first-page access check");
            Assert(grid.Items.Count==50&&next.IsEnabled&&reads==0&&!probes.Contains("pc04.example.invalid"),
                "first page loaded; disabled AD account not probed; no automatic BIOS read");
            Assert(grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Name=="PC02").Access=="No access"&&
                grid.Items.Cast<DirectoryComputerView>().Single(r=>r.Name=="PC03").Access=="No response","separate access statuses");
            access.SelectedItem="No access";Pump();
            Assert(grid.Items.Count==1&&((DirectoryComputerView)grid.Items[0]).Name=="PC02"&&probes.Count==49,
                "status filter only changes visible rows");
            Find<CheckBox>("AutoReadBios").IsChecked=false;
            grid.SelectedIndex=0;Pump();
            Assert(read.IsEnabled&&reads==0&&probes.Count==49,"manual-mode row selection does not read BIOS or trigger access check");
            access.SelectedItem="All statuses";account.SelectedItem="Disabled";Pump();
            Assert(grid.Items.Count==1&&((DirectoryComputerView)grid.Items[0]).Name=="PC04","disabled account filter");
            account.SelectedItem="All accounts";os.SelectedItem="Windows 11";search.Text="OU=Lab";Pump();
            Assert(grid.Items.Count==27&&probes.Count==49&&loads==1,"combined local filters do not query LDAP or WMI");
            os.SelectedItem="All OS";search.Clear();Pump();
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>probes.Count==52&&refresh.IsEnabled,"automatic next page status check");
            Assert(grid.Items.Count==3&&previous.IsEnabled&&reads==0,"next page uses remaining directory records");
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(probes.Count==52&&refresh.IsEnabled,"returning to checked page does not repeat access check");
            var pageNumber=Find<TextBox>("RosterPageNumber");var go=Find<Button>("GoToRosterPage");
            Assert(pageNumber.Text=="1"&&pageNumber.IsEnabled&&!go.IsEnabled,"current page is synchronized");
            pageNumber.Text="0";Pump();Assert(!go.IsEnabled,"zero page rejected");
            pageNumber.Text="3";Pump();Assert(!go.IsEnabled,"page outside filtered results rejected");
            pageNumber.Text="2";Pump();Assert(go.IsEnabled,"valid page jump enabled");
            go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            WaitFor(()=>grid.Items.Count==3&&refresh.IsEnabled,"jump to second page");
            Assert(pageNumber.Text=="2"&&probes.Count==52&&reads==0,"jump uses cached observations without BIOS read");
            pageNumber.Text="1";Pump();go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(grid.Items.Count==50&&pageNumber.Text=="1"&&probes.Count==52,"jump returns directly to first page");
            search.Text="missing-computer";Pump();
            Assert(grid.Items.Count==0&&pageNumber.Text==""&&!pageNumber.IsEnabled&&!go.IsEnabled,"empty filter disables page navigation");
            search.Clear();Pump();
            Assert(pageNumber.Text=="1"&&pageNumber.IsEnabled,"filter reset restores page navigation");
            auto.IsChecked=false;Pump();
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>loads==2&&refresh.IsEnabled,"manual refresh with auto-check disabled");
            Assert(probes.Count==52&&grid.Items.Cast<DirectoryComputerView>().Count(r=>r.Access=="Not checked")==49,
                "refresh with auto check disabled resets observations without contacting clients");
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>probes.Count==101&&refresh.IsEnabled,"explicit status check");
            Assert(reads==0&&loads==2,"explicit status check still never reads BIOS settings");
            var matching=Find<Button>("CheckMatchingRosterStatus");
            access.SelectedItem="Not checked";Pump();
            Assert(grid.Items.Count==3&&matching.IsEnabled,"unobserved accounts beyond first page are selectable");
            matching.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>probes.Count==104&&refresh.IsEnabled,"explicit filtered check covers former hidden page");
            Assert(grid.Items.Count==0&&reads==0,"matching check updates observations and refreshes filter");
            access.SelectedItem="All statuses";Pump();
            matching.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>probes.Count==156&&refresh.IsEnabled,"explicit scope check crosses two pages");
            Assert(reads==0&&loads==2&&!probes.Contains("pc04.example.invalid"),"scope check skips disabled accounts without BIOS reads or LDAP refresh");
            var large=Enumerable.Range(1,100000).Select(i=>new DirectoryComputer($"PC{i:D6}",$"pc{i:D6}.example.invalid",
                $"CN=PC{i:D6},DC=example,DC=invalid","Windows 11",true)).ToArray();
            window.PresentDirectory(new("Complete","Synthetic large roster","dc.example.invalid","example.invalid","DC=example,DC=invalid",large));
            Pump();
            pageNumber.Text="2001";Pump();Assert(!go.IsEnabled,"large roster rejects an out-of-range page");
            pageNumber.Text="2000";Pump();Assert(go.IsEnabled,"large roster supports direct final page");
            go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(grid.Items.Count==50&&pageNumber.Text=="2000"&&
                ((DirectoryComputerView)grid.Items[0]).Name=="PC099951"&&
                ((DirectoryComputerView)grid.Items[49]).Name=="PC100000"&&probes.Count==156&&reads==0,
                "100k directory roster jumps directly to the final page without network calls");
            Console.WriteLine("PASS: automatic AD roster, local filters, bounded page checks and explicit BIOS read separation.");
        }
        finally{WaitFor(()=>FindIdle(window),"directory fixture cleanup");window.Close();}
        static bool FindIdle(Window window)=>!window.Dispatcher.HasShutdownStarted&&
            window.IsLoaded; // synthetic calls above finish synchronously or through WaitFor
    }

    private static void ExerciseBiosPasswordSession()
    {
        static System.Security.SecureString Secret(string value)
        {
            var secret=new System.Security.SecureString();
            foreach(char c in value)secret.AppendChar(c);
            secret.MakeReadOnly();return secret;
        }
        BiosPasswordSession.ClearAll();
        try
        {
            Assert(BiosPasswordSession.Source("Opcode")==SvpSource.None,"no initial SVP");
            using var common=Secret("FixtureGlobal!");
            BiosPasswordSession.Set(common,false);
            Assert(BiosPasswordSession.Source("Opcode")==SvpSource.Global&&
                BiosPasswordSession.Source("Legacy")==SvpSource.None,"compatible default; no unsupported legacy fallback");
            var input=new BiosPasswordInput();input.Configure("Opcode");
            var use=(CheckBox)input.Children[0];var manual=(PasswordBox)input.Children[2];
            Assert(use.IsChecked==true&&manual.Password.Length==0&&manual.Visibility==Visibility.Collapsed,
                "common password selected without filling PasswordBox");
            using(var selected=input.Take())
                Assert(selected?.Source==SvpSource.Global&&selected.Read()=="FixtureGlobal!","session candidate selected");
            use.IsChecked=false;manual.Password="FixtureDevice1";
            using(var individual=input.Take())
            {
                Assert(individual?.Source==SvpSource.Manual&&manual.Password.Length==0,"individual input clears immediately");
                BiosPasswordSession.RememberManual(individual!);
            }
            using(var selected=BiosPasswordSession.Acquire("Legacy"))
                Assert(selected?.Source==SvpSource.ThisComputer&&selected.Read()=="FixtureDevice1","local override precedes common");
            string remoteKeyA=BiosPasswordSession.RemoteKey("pc-a.example.invalid",new string('A',64));
            string remoteKeyB=BiosPasswordSession.RemoteKey("pc-b.example.invalid",new string('B',64));
            using(var remoteGlobal=BiosPasswordSession.AcquireRemote("Opcode",remoteKeyA))
                Assert(remoteGlobal?.Source==SvpSource.Global&&remoteGlobal.Read()=="FixtureGlobal!","remote ignores local device override");
            Assert(BiosPasswordSession.AcquireRemote("Legacy",remoteKeyA) is null,"remote never falls back to local legacy override");
            BiosPasswordSession.RequireRemoteIndividual(remoteKeyA);
            Assert(BiosPasswordSession.AcquireRemote("Opcode",remoteKeyA) is null&&
                BiosPasswordSession.RemoteSource("Opcode",remoteKeyB)==SvpSource.Global,"remote refusal scoped to one device");
            using(var replacement=Secret("FixtureRemote1"))BiosPasswordSession.SetRemote(remoteKeyA,"Opcode",replacement);
            using(var remoteIndividual=BiosPasswordSession.AcquireRemote("Opcode",remoteKeyA))
                Assert(remoteIndividual?.Source==SvpSource.ThisComputer&&remoteIndividual.Read()=="FixtureRemote1","remote override separate from local");
            using(var localIndividual=BiosPasswordSession.Acquire("Legacy"))
                Assert(localIndividual?.Read()=="FixtureDevice1","remote override does not replace local SVP");
            var remoteInput=new BiosPasswordInput();remoteInput.Configure("Opcode",remoteKeyA);
            using(var remoteSelected=remoteInput.Take())
                Assert(remoteSelected?.Read()=="FixtureRemote1","remote GUI uses device-scoped override");
            BiosPasswordSession.Clear(true);
            Assert(BiosPasswordSession.Source("Opcode")==SvpSource.Global,"clearing override keeps global");
            var row=Codec.ParseSetting("WakeonLAN,Disabled;[Optional:Automatic,Disabled,Primary]")!;
            var inventory=new Inventory("LENOVO","Synthetic desktop","TEST",2,
                ["Lenovo_BiosSetting","Lenovo_BiosPasswordSettings","Lenovo_SetBiosSetting","Lenovo_SaveBiosSettings","Lenovo_WmiOpcodeInterface"],
                [row],[],DateTimeOffset.UtcNow){ProductName="ThinkCentre M70t Gen 5 (synthetic)",SystemFamily="ThinkCentre"};
            int submissions=0,prompts=0;
            bool receivedDefault=false;
            var window=new AuthenticatedSettingWindow(inventory,new("WakeonLAN","Disabled","Automatic"),true,
                new SvpApplyActions(()=>true,_=>true,secret=>{
                    submissions++;receivedDefault=secret=="FixtureGlobal!";
                    return new ApplyResult("AuthenticationFailed","Synthetic refusal; no Save."){AuthenticationRejected=true};
                },owner=>{
                    prompts++;
                    Assert(owner.Dispatcher.CheckAccess()&&BiosPasswordSession.Source("Opcode")==SvpSource.None,
                        "failed shared password suppressed before individual prompt");
                    using var replacement=Secret("FixtureDevice2");
                    BiosPasswordSession.Set(replacement,true);
                })){ShowActivated=false,ShowInTaskbar=false};
            try
            {
                window.Show();Pump();window.UpdateLayout();
                IEnumerable<System.Windows.DependencyObject> Visuals(System.Windows.DependencyObject node)
                {
                    yield return node;
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                        foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i)))yield return child;
                }
                var apply=Visuals(window).OfType<Button>().Single(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="SubmitSvpChange");
                Assert(apply.IsEnabled,"synthetic eligible SVP operation ready");
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitFor(()=>prompts==1,"individual password prompt after refusal");
                Assert(receivedDefault&&submissions==1&&window.WriteAttempted&&!apply.IsEnabled,"one submission only after rejection");
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                Assert(submissions==1&&prompts==1,"second click cannot retry firmware");
                using(var selected=BiosPasswordSession.Acquire("Opcode"))
                    Assert(selected?.Source==SvpSource.ThisComputer&&selected.Read()=="FixtureDevice2","individual candidate retained separately, not submitted");
                Assert(BiosPasswordSession.Description.Contains("Global SVP: configured")&&!BiosPasswordSession.Description.Contains("Fixture"),"nonsecret session status");
            }
            finally{window.Close();}
            BiosPasswordSession.RequireIndividual();
            Assert(BiosPasswordSession.Source("Opcode")==SvpSource.None&&BiosPasswordSession.Description.Contains("Global SVP: configured"),"cancelling individual prompt does not restore default");
            BiosPasswordSession.ClearAll();
            Assert(BiosPasswordSession.Acquire("Opcode") is null,"session cleared");
            Console.WriteLine("PASS: native shared/individual SVP selection and refusal workflow; no actual firmware methods called.");
        }
        finally{BiosPasswordSession.ClearAll();}
    }

    private static void ExerciseAcceptanceEditor()
    {
        string root=Path.Combine(Path.GetTempPath(),"LBM-GuiAcceptance-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string source=Path.Combine(root,"Redacted.txt"),first=Path.Combine(root,"First.json"),
            second=Path.Combine(root,"Second.json");
        byte[] evidence=System.Text.Encoding.UTF8.GetBytes("Synthetic local fixture; no hardware claim.");
        File.WriteAllBytes(source,evidence);
        string digest=Convert.ToHexString(SHA256.HashData(evidence)),pin=new string('A',64);
        string staged=Path.Combine(root,digest+".evidence");
        var saves=new Queue<string>(new[]{first,second});
        int discardRequests=0;
        var dialogs=new PilotAcceptanceDialogs(_=>first,_=>source,_=>root,
            _=>saves.Dequeue(),_=>{discardRequests++;return true;});
        var window=new PilotAcceptanceWindow(dialogs){ShowActivated=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=10,Top=10,Width=960,Height=700};
        try
        {
            window.Show();Pump();window.UpdateLayout();
            T Control<T>(string name) where T:FrameworkElement=>
                window.FindName(name) as T??throw new InvalidOperationException("Missing acceptance control "+name);
            Button B(string name)=>Control<Button>(name);
            void Click(string name)
            {
                var button=B(name);Assert(button.IsEnabled,"acceptance action enabled: "+name);
                Assert(button.Dispatcher.CheckAccess()&&
                    System.Threading.SynchronizationContext.Current is DispatcherSynchronizationContext,
                    "acceptance action executes on dispatcher context");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Pump();
            }
            void Enter(string name,string value)
            {
                var box=Control<TextBox>(name);
                Assert(box.IsEnabled,"acceptance input enabled: "+name);
                box.SetCurrentValue(TextBox.TextProperty,value);Pump();
            }
            void WaitIdle(string label)=>WaitFor(()=>B("CloseChecklist").IsEnabled,label);
            void HasStatus(string expected)=>Assert(Control<TextBlock>("Status").Text.Contains(expected,StringComparison.Ordinal),
                "acceptance status "+expected);
            const string testedVersion="0.1.0-preview.4";
            Assert(!B("NewChecklist").IsEnabled&&!B("CheckEvidence").IsEnabled,"acceptance requires independent pins");
            Enter("TestedVersion",testedVersion);Enter("ZipPin",pin);
            Click("BrowseEvidenceFolder");Assert(Control<TextBox>("EvidenceFolder").Text==root,"selected evidence folder");
            Click("NewChecklist");
            var cases=Control<DataGrid>("Cases");
            Assert(cases.Items.Count==15&&cases.SelectedIndex==0,"new GUI checklist selects first of 15 cases");
            Assert(!Control<TextBox>("ZipPin").IsEnabled&&!B("CheckEvidence").IsEnabled,"draft pins locked; unsaved review disabled");
            var choice=Control<ComboBox>("Outcome");
            Assert((string?)choice.SelectedItem=="NotTested","new bound case initially NotTested");
            choice.SetCurrentValue(ComboBox.SelectedItemProperty,"Pass");Pump();
            Enter("TestedTime","2026-01-01T12:00:00+02:00");
            Enter("TestEnvironment","Synthetic ThinkCentre / Windows fixture");
            Enter("TestNotes","Fixture only; no physical hardware");
            Click("AddEvidence");WaitIdle("stage evidence");HasStatus("Evidence bytes copied or matched");
            Assert(Control<TextBox>("EvidenceDigests").Text==digest&&File.ReadAllBytes(staged).SequenceEqual(evidence),
                "GUI evidence selection stages identical bytes and fills digest");
            Click("SaveChecklist");WaitIdle("save first checklist");HasStatus("Saved new checklist");
            byte[] original=File.ReadAllBytes(first);
            var saved=PilotAcceptance.Load(first,testedVersion,pin,DateTimeOffset.UtcNow).Manifest;
            var item=saved.Items.Single(i=>i.Id=="ThinkCentre");
            Assert(item.Outcome=="Pass"&&item.TestedUtc?.Offset==TimeSpan.FromHours(2)&&
                item.Environment=="Synthetic ThinkCentre / Windows fixture"&&item.Notes=="Fixture only; no physical hardware"&&
                item.EvidenceSha256.SequenceEqual(new[]{digest})&&saved.Items.Count(i=>i.Outcome=="NotTested")==14,
                "GUI bindings persisted exact claims; other cases unchanged");
            Click("CheckEvidence");WaitIdle("check incomplete checklist");
            HasStatus("Incomplete: 1/15");HasStatus("Manual review required");
            Click("ClearDraft");
            Assert(discardRequests==0&&!B("CheckEvidence").IsEnabled&&B("OpenChecklist").IsEnabled,"clean draft clears without prompt");
            Click("OpenChecklist");WaitIdle("reopen saved checklist");HasStatus("Saved checklist loaded");
            Assert((string?)choice.SelectedItem=="Pass"&&Control<TextBox>("EvidenceDigests").Text==digest&&
                Control<TextBox>("TestNotes").Text==item.Notes,"reopened controls restore saved values");
            File.WriteAllText(staged,"synthetic changed evidence");
            Click("CheckEvidence");WaitIdle("check changed bytes");HasStatus("Incomplete: 0/15");HasStatus("Missing/changed: ThinkCentre");
            File.WriteAllBytes(staged,evidence);
            Enter("TestNotes","Edited synthetic result");
            Assert(!B("CheckEvidence").IsEnabled,"editing invalidates saved check");
            Click("SaveChecklist");WaitIdle("save edited checklist");
            Assert(File.ReadAllBytes(first).SequenceEqual(original),"GUI create-only save preserves prior manifest");
            var edited=PilotAcceptance.Load(second,testedVersion,pin,DateTimeOffset.UtcNow).Manifest;
            Assert(edited.Items.Single(i=>i.Id=="ThinkCentre").Notes=="Edited synthetic result","edited claims persisted");
            var changed=edited with{Items=edited.Items.Select(i=>i.Id=="ThinkCentre"?i with{Notes="Externally changed fixture"}:i).ToArray()};
            File.WriteAllBytes(second,JsonSerializer.SerializeToUtf8Bytes(changed,Codec.Json));
            Click("CheckEvidence");WaitIdle("check changed manifest");HasStatus("Saved manifest changed externally");
            Assert(!B("CheckEvidence").IsEnabled,"external change invalidates saved identity");
            Click("ClearDraft");
            Assert(discardRequests==1&&saves.Count==0&&File.Exists(staged)&&File.Exists(first)&&File.Exists(second),
                "discard prompt used; existing files retained");
            Console.WriteLine("PASS: native acceptance editor create/edit/stage/save/reopen/check/tamper workflow.");
        }
        finally
        {
            try{WaitFor(()=>window.FindName("CloseChecklist") is Button{IsEnabled:true},"acceptance cleanup idle");}
            finally{window.Close();Directory.Delete(root,true);}
        }
    }
    private static void Pump()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    private static void WaitFor(Func<bool> condition,string label)
    {
        var elapsed=Stopwatch.StartNew();
        while(!condition())
        {
            if(elapsed.Elapsed>TimeSpan.FromSeconds(30))throw new TimeoutException(label);
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(15)};
            timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);timer.Stop();
        }
        Pump();
    }

    private static void Assert(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException("FAIL: "+label);
        Console.WriteLine("PASS: "+label);
    }
}

