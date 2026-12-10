using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class DirectoryInventoryWindow:Window
{
    private readonly TextBox controller=new(){Text="auto"},prefix=new(),baseDn=new(),host=new(){MaxLength=253};
    private readonly Func<string,string?,RemoteInventoryReport> scanManual;
    private bool synchronizingSelection;
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly DataGrid computers=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Extended,EnableRowVirtualization=true,MinHeight=100};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button search=MakeButton("Search AD"),scan=MakeButton("Read BIOS"),
        copy=MakeButton("Copy JSON"),export=MakeButton("Export JSON..."),close=MakeButton("Close"),
        discover=MakeButton("Discover domain"),browse=MakeButton("Select OU..."),compliance=MakeButton("Compliance..."),deployment=MakeButton("Plan deployment..."),firmware=MakeButton("Smart BIOS Update...");
    private readonly Button session=MakeButton("Domain Session");
    private readonly TextBlock sessionInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
    private readonly TextBlock targetInfo=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,3)};
    private readonly ComboBox degree=new(){Width=62,ItemsSource=new[]{1,2,4,8},SelectedItem=4};
    private readonly StackPanel parallelOptions=new(){Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed};
    private DirectoryContextReport? authenticatedContext;
    private readonly ProgressBar progress=new(){Height=6};
    private readonly StackPanel fields=new();
    private bool busy;
    private DirectoryInventoryReport? directory;

    public DirectoryInventoryWindow():this(RemoteBiosInventory.ScanManual){}
    internal DirectoryInventoryWindow(Func<string,string?,RemoteInventoryReport> scanManual)
    {
        this.scanManual=scanManual;
        Title="Remote / Active Directory — inventory";
        Width=920;Height=690;MinWidth=500;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),
            GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=height});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="Remote BIOS inventory",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{Text="Enter a computer name or IP directly, or select computers from AD. Only Read BIOS starts inventory.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,8)});
        sessionInfo.Text=RemoteDomainSession.Description;
        heading.Children.Add(sessionInfo);root.Children.Add(heading);
        AddField("Domain controller (auto or FQDN)",controller);
        AddField("Computer name prefix",prefix);
        AddField("Search base DN (optional; default domain)",baseDn);
        var searchRow=new WrapPanel();
        UiBrand.IconButton(session,"\uE77B");
        foreach(var (button,glyph) in new (Button,string)[]{(discover,"\uE968"),(browse,"\uE8B7"),(search,"\uE721"),
            (compliance,"\uE9F9"),(deployment,"\uE8A5"),(firmware,"\uE896")})UiBrand.IconButton(button,glyph);
        searchRow.Children.Add(session);searchRow.Children.Add(discover);searchRow.Children.Add(browse);searchRow.Children.Add(search);
        var more=new Expander{Header="Fleet actions",Margin=new Thickness(0,3,0,3)};
        var fleetActions=new WrapPanel();
        foreach(var b in new[]{compliance,deployment,firmware})fleetActions.Children.Add(b);
        more.Content=fleetActions;fields.Children.Add(searchRow);fields.Children.Add(more);
        var scroll=new ScrollViewer{Content=fields,MaxHeight=200,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetRow(scroll,1);root.Children.Add(scroll);
        System.Windows.Automation.AutomationProperties.SetAutomationId(computers,"DirectoryComputers");
        Column("Computer","Name",1);
        Column("DNS hostname","DnsHostName",2);
        Column("Operating system","OperatingSystem",1.5);
        Column("Account","State",0.7);
        Grid.SetRow(computers,2);root.Children.Add(computers);
        var scanArea=new StackPanel{Margin=new Thickness(0,8,0,6)};
        scanArea.Children.Add(targetInfo);
        System.Windows.Automation.AutomationProperties.SetAutomationId(host,"ManualComputerTarget");
        System.Windows.Automation.AutomationProperties.SetName(host,"Computer name, FQDN or IP address");
        System.Windows.Automation.AutomationProperties.SetAutomationId(scan,"ReadRemoteBios");
        host.ToolTip="Computer name, FQDN, IPv4 or IPv6. IP requires matching reverse/forward DNS for Kerberos.";
        var scanRow=new DockPanel();
        DockPanel.SetDock(scan,Dock.Right);scanRow.Children.Add(scan);scanRow.Children.Add(host);
        parallelOptions.Children.Add(new TextBlock{Text="Parallel queries",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,8,3)});
        parallelOptions.Children.Add(degree);
        scanArea.Children.Add(scanRow);scanArea.Children.Add(parallelOptions);scanArea.Children.Add(status);scanArea.Children.Add(progress);
        Grid.SetRow(scanArea,3);root.Children.Add(scanArea);
        Grid.SetRow(report,4);root.Children.Add(report);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var button in new[]{copy,export,close})actions.Children.Add(button);
        Grid.SetRow(actions,5);root.Children.Add(actions);Content=root;
        foreach(var input in new[]{controller,prefix,baseDn})
            input.TextChanged+=(_,_)=>{directory=null;computers.ItemsSource=null;host.Clear();Update();};
        host.TextChanged+=(_,_)=>{
            // Editing the manual target must not leave an unrelated AD
            // selection eligible for fleet operations.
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
                if(computers.SelectedItems.Count==1&&computers.SelectedItem is DirectoryComputer item&&directory?.Domain is string domain&&
                    DirectoryInventoryPolicy.Eligible(item,domain))host.Text=item.DnsHostName;
                else host.Clear();
            }
            finally{synchronizingSelection=false;}
            Update();
        };
        session.Click+=(_,_)=>{
            if(busy)return;
            if(new RemoteDomainSessionWindow(){Owner=this}.ShowDialog()==true)
            {
                authenticatedContext=null;directory=null;computers.ItemsSource=null;host.Clear();report.Clear();
                controller.Text="auto";baseDn.Clear();sessionInfo.Text=RemoteDomainSession.Description;
                status.Text="Domain session changed. Select scope or search again.";Update();
            }
        };
        discover.Click+=async(_,_)=>await DiscoverAsync();
        browse.Click+=async(_,_)=>await BrowseAsync();
        search.Click+=async(_,_)=>await SearchAsync();
        scan.Click+=async(_,_)=>await ScanAsync();
        firmware.Click+=(_,_)=>{
            if(busy)return;
            var targets=SelectedTargets();
            if(targets.Length>0)new FleetFirmwareWindow(targets){Owner=this}.ShowDialog();
        };
        deployment.Click+=(_,_)=>{
            if(busy)return;
            var targets=SelectedTargets();
            if(targets.Length>0)new FleetDeploymentWindow(targets){Owner=this}.ShowDialog();
        };
        copy.Click+=(_,_)=>{try{if(report.Text.Length>0)Clipboard.SetText(report.Text);}catch(Exception ex){status.Text=ex.Message;}};
        export.Click+=(_,_)=>Export();
        compliance.Click+=(_,_)=>{if(!busy)new FleetComplianceWindow(){Owner=this}.ShowDialog();};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="A network query is still running."; }};
        status.Text="Enter a computer name or IP, or search AD. No automatic DNS or BIOS scan while typing.";
        Update();
    }

    private static Button MakeButton(string text)=>new(){Content=text,Padding=new Thickness(10,4,10,4),
        Margin=new Thickness(5,0,0,4),MinHeight=28};
    private void AddField(string label,TextBox input)
    {
        fields.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap});
        input.Margin=new Thickness(0,2,0,5);
        System.Windows.Automation.AutomationProperties.SetName(input,label);
        fields.Children.Add(input);
    }
    private void Column(string title,string binding,double size)=>computers.Columns.Add(new DataGridTextColumn{
        Header=title,Binding=new Binding(binding),Width=new DataGridLength(size,DataGridLengthUnitType.Star)});
    private void Update()
    {
        fields.IsEnabled=computers.IsEnabled=!busy;
        host.IsEnabled=!busy;
        bool validController=controller.Text.Trim().Equals("auto",StringComparison.OrdinalIgnoreCase)||
            DirectoryInventoryPolicy.ValidFqdn(controller.Text.Trim());
        discover.IsEnabled=browse.IsEnabled=!busy&&validController;
        search.IsEnabled=!busy&&validController&&DirectoryInventoryPolicy.ValidPrefix(prefix.Text.Trim());
        string[] selected=SelectedTargets();
        bool multiple=computers.SelectedItems.Count>1;
        var readTargets=ReadTargets(selected,multiple);
        targetInfo.Text=multiple?$"{selected.Length} eligible selected computers. No read until you click Read BIOS.":
            "Computer name / FQDN / IP address (manual entry or AD selection)";
        string label=multiple?$"Read BIOS ({selected.Length})":"Read BIOS";
        if(!Equals(System.Windows.Automation.AutomationProperties.GetName(scan),label))
            UiBrand.IconButton(scan,"\uE9F9",label);
        scan.IsEnabled=!busy&&readTargets.Length>0;
        parallelOptions.Visibility=multiple?Visibility.Visible:Visibility.Collapsed;
        degree.IsEnabled=!busy;
        deployment.IsEnabled=firmware.IsEnabled=!busy&&selected.Length>0;
        compliance.IsEnabled=!busy;
        copy.IsEnabled=export.IsEnabled=!busy&&report.Text.Length>0;
        session.IsEnabled=close.IsEnabled=!busy;progress.IsIndeterminate=busy;
    }
    private string[] SelectedTargets()
    {
        if(directory?.Domain is not string domain||computers.SelectedItems.Count==0)return [];
        var rows=computers.SelectedItems.OfType<DirectoryComputer>().ToArray();
        if(rows.Length!=computers.SelectedItems.Count||rows.Any(r=>!DirectoryInventoryPolicy.Eligible(r,domain)))
            return [];
        return RemoteBatchInventory.Targets(rows.Select(r=>r.DnsHostName));
    }
    private string[] ReadTargets(string[] selected,bool multiple)
    {
        if(multiple)return selected;
        string target=host.Text.Trim();
        return ManualRemoteTarget.ValidInput(target)?[target]:[];
    }
    private void Begin(string message){busy=true;report.Clear();status.Text=message;Update();}
    private void ShowReport(object value)=>report.Text=JsonSerializer.Serialize(value,Codec.Json);
    private async Task<DirectoryContextReport?> DiscoverContext()
    {
        if(busy)return null;
        string dc=controller.Text.Trim();
        Begin("Discovering and authenticating a domain controller...");
        try
        {
            var result=await Task.Run(()=>ActiveDirectoryInventory.Discover(dc));
            ShowReport(result);status.Text=result.Status+": "+result.Message;
            authenticatedContext=result.Status is "Complete" or "Partial"?result:null;
            return authenticatedContext;
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+ex.Message;return null;}
        finally{busy=false;Update();}
    }
    private async Task DiscoverAsync()
    {
        var context=await DiscoverContext();
        if(context?.Controller is not string dc)return;
        var dialog=new DirectoryControllerWindow(context){Owner=this};
        if(dialog.ShowDialog()==true&&dialog.SelectedController is string selected)
        {
            controller.Text=selected;
            baseDn.Text=context.NamingContext??"";
            status.Text="Controller selected: "+selected+". The next LDAP query authenticates it independently.";
        }
    }
    private async Task BrowseAsync()
    {
        // Reuse only an already authenticated exact DC. Selecting a
        // candidate does not authenticate it or search computers.
        var context=authenticatedContext?.Controller is string known&&
            known.Equals(controller.Text.Trim(),StringComparison.OrdinalIgnoreCase)?
            authenticatedContext:await DiscoverContext();
        if(context?.Controller is not string dc||context.NamingContext is not string nc)return;
        var dialog=new DirectoryOuWindow(dc,nc){Owner=this};
        if(dialog.ShowDialog()==true&&dialog.SelectedDn is string dn)
        {
            controller.Text=dc;baseDn.Text=dn;
            status.Text="Selected directory scope: "+dn;
        }
    }
    private async Task SearchAsync()
    {
        if(!search.IsEnabled)return;
        string dc=controller.Text.Trim(),p=prefix.Text.Trim(),dn=baseDn.Text.Trim();
        Begin("Searching Active Directory with "+RemoteDomainSession.Description+"...");
        directory=null;computers.ItemsSource=null;host.Clear();
        try
        {
            PresentDirectory(await Task.Run(()=>ActiveDirectoryInventory.Search(dc,p,dn)));
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+ex.Message;}
        finally{busy=false;Update();}
    }
    internal void PresentDirectory(DirectoryInventoryReport result)
    {
        directory=result;computers.ItemsSource=result.Computers??[];
        ShowReport(result);status.Text=result.Status+": "+result.Message;
        Update();
    }
    private async Task ScanAsync()
    {
        if(!scan.IsEnabled)return;
        var targets=ReadTargets(SelectedTargets(),computers.SelectedItems.Count>1);
        if(targets.Length==0)return;
        if(targets.Length>1)
        {
            // This is an explicit Read BIOS click, not a selection event.
            int parallel=degree.SelectedItem is int d?d:RemoteBatchInventory.DefaultParallelism;
            new RemoteBatchWindow(targets,parallel,true){Owner=this}.ShowDialog();
            return;
        }
        string target=targets[0];
        string? domainHint=directory?.Domain??authenticatedContext?.Domain??Environment.GetEnvironmentVariable("USERDNSDOMAIN");
        Begin("Resolving target and reading BIOS: "+target);
        try
        {
            var result=await Task.Run(()=>scanManual(target,domainHint));
            ShowReport(result);
            status.Text=result.Status+": "+result.Message;
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+ex.Message;}
        finally{busy=false;Update();}
    }
    private void Export()
    {
        if(busy||report.Text.Length==0)return;
        var picker=new SaveFileDialog{Filter="JSON report (*.json)|*.json",AddExtension=true,
            FileName="Lenovo-Inventory-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+".json",
            OverwritePrompt=true};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            using var output=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            using var writer=new StreamWriter(output);
            writer.Write(report.Text);writer.Flush();output.Flush(true);
            status.Text="Report saved. Treat directory and BIOS inventory as internal data.";
        }
        catch(Exception ex){status.Text="Export not completed: "+ex.Message;}
    }
}
