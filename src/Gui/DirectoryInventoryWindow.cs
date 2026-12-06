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
    private readonly TextBox controller=new(){Text="auto"},prefix=new(),baseDn=new(),host=new();
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly DataGrid computers=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Extended,EnableRowVirtualization=true,MinHeight=100};
    private readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly Button search=MakeButton("Search AD"),scan=MakeButton("Read BIOS"),
        copy=MakeButton("Copy JSON"),export=MakeButton("Export JSON..."),close=MakeButton("Close"),
        discover=MakeButton("Discover domain"),browse=MakeButton("Browse OU..."),batch=MakeButton("Read selected..."),compliance=MakeButton("Compliance..."),deployment=MakeButton("Plan deployment..."),firmware=MakeButton("Smart BIOS Update...");
    private readonly ProgressBar progress=new(){Height=6};
    private readonly StackPanel fields=new();
    private bool busy;
    private DirectoryInventoryReport? directory;

    public DirectoryInventoryWindow()
    {
        Title="Remote / Active Directory — inventory";
        Width=920;Height=690;MinWidth=500;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;FontSize=13;
        var root=new Grid{Margin=new Thickness(14)};
        foreach(var height in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),
            GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})
            root.RowDefinitions.Add(new RowDefinition{Height=height});
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="Remote BIOS inventory",FontSize=22,FontWeight=FontWeights.SemiBold});
        heading.Children.Add(new TextBlock{Text="Uses the current Windows credentials. LDAP Kerberos signing/sealing and WMI packet privacy. Read-only; no remote changes.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,8)});
        root.Children.Add(heading);
        AddField("Domain controller (auto or FQDN)",controller);
        AddField("Computer name prefix",prefix);
        AddField("Search base DN (optional; default domain)",baseDn);
        var searchRow=new WrapPanel();
        searchRow.Children.Add(discover);searchRow.Children.Add(browse);searchRow.Children.Add(search);searchRow.Children.Add(compliance);searchRow.Children.Add(deployment);searchRow.Children.Add(firmware);
        fields.Children.Add(searchRow);
        var scroll=new ScrollViewer{Content=fields,MaxHeight=200,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetRow(scroll,1);root.Children.Add(scroll);
        Column("Computer","Name",1);
        Column("DNS hostname","DnsHostName",2);
        Column("Operating system","OperatingSystem",1.5);
        Column("Account","State",0.7);
        Grid.SetRow(computers,2);root.Children.Add(computers);
        var scanArea=new StackPanel{Margin=new Thickness(0,8,0,6)};
        scanArea.Children.Add(new TextBlock{Text="Selected or explicit domain computer FQDN",Margin=new Thickness(0,0,0,3)});
        var scanRow=new DockPanel();
        DockPanel.SetDock(scan,Dock.Right);scanRow.Children.Add(scan);DockPanel.SetDock(batch,Dock.Right);scanRow.Children.Add(batch);scanRow.Children.Add(host);
        scanArea.Children.Add(scanRow);scanArea.Children.Add(status);scanArea.Children.Add(progress);
        Grid.SetRow(scanArea,3);root.Children.Add(scanArea);
        Grid.SetRow(report,4);root.Children.Add(report);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var button in new[]{copy,export,close})actions.Children.Add(button);
        Grid.SetRow(actions,5);root.Children.Add(actions);Content=root;
        foreach(var input in new[]{controller,prefix,baseDn})
            input.TextChanged+=(_,_)=>{directory=null;computers.ItemsSource=null;host.Clear();Update();};
        host.TextChanged+=(_,_)=>Update();
        computers.SelectionChanged+=(_,_)=>{
            if(computers.SelectedItems.Count==1&&computers.SelectedItem is DirectoryComputer item&&directory?.Domain is string domain&&
                DirectoryInventoryPolicy.Eligible(item,domain))host.Text=item.DnsHostName;
            else host.Clear();
            Update();
        };
        discover.Click+=async(_,_)=>await DiscoverAsync();
        browse.Click+=async(_,_)=>await BrowseAsync();
        search.Click+=async(_,_)=>await SearchAsync();
        scan.Click+=async(_,_)=>await ScanAsync();
        batch.Click+=(_,_)=>OpenBatch();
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
        status.Text="Discover the current domain, browse an OU, or enter a target FQDN. No automatic host scans.";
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
        fields.IsEnabled=computers.IsEnabled=host.IsEnabled=!busy;
        bool validController=controller.Text.Trim().Equals("auto",StringComparison.OrdinalIgnoreCase)||
            DirectoryInventoryPolicy.ValidFqdn(controller.Text.Trim());
        discover.IsEnabled=browse.IsEnabled=!busy&&validController;
        search.IsEnabled=!busy&&validController&&DirectoryInventoryPolicy.ValidPrefix(prefix.Text.Trim());
        scan.IsEnabled=!busy&&DirectoryInventoryPolicy.ValidFqdn(host.Text.Trim());
        batch.IsEnabled=deployment.IsEnabled=firmware.IsEnabled=!busy&&SelectedTargets().Length>0;
        compliance.IsEnabled=!busy;
        copy.IsEnabled=export.IsEnabled=!busy&&report.Text.Length>0;
        close.IsEnabled=!busy;progress.IsIndeterminate=busy;
    }
    private string[] SelectedTargets()
    {
        if(directory?.Domain is not string domain||computers.SelectedItems.Count==0)return [];
        var rows=computers.SelectedItems.OfType<DirectoryComputer>().ToArray();
        if(rows.Length!=computers.SelectedItems.Count||rows.Any(r=>!DirectoryInventoryPolicy.Eligible(r,domain)))
            return [];
        return RemoteBatchInventory.Targets(rows.Select(r=>r.DnsHostName));
    }
    private void OpenBatch()
    {
        if(busy)return;
        var targets=SelectedTargets();
        if(targets.Length==0)return;
        new RemoteBatchWindow(targets){Owner=this}.ShowDialog();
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
            return result.Status is "Complete" or "Partial"?result:null;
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
        var context=await DiscoverContext();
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
        Begin("Searching Active Directory with the current Windows credentials...");
        directory=null;computers.ItemsSource=null;host.Clear();
        try
        {
            directory=await Task.Run(()=>ActiveDirectoryInventory.Search(dc,p,dn));
            computers.ItemsSource=directory.Computers??[];
            ShowReport(directory);
            status.Text=directory.Status+": "+directory.Message;
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+ex.Message;}
        finally{busy=false;Update();}
    }
    private async Task ScanAsync()
    {
        if(!scan.IsEnabled)return;
        string target=host.Text.Trim();
        Begin("Reading remote hardware identity and Lenovo BIOS settings: "+target);
        try
        {
            var result=await Task.Run(()=>RemoteBiosInventory.Scan(target));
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
