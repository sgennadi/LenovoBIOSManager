using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class ProfileReportingWindow:Window
{
    private readonly TextBox manifest=new(){IsReadOnly=true},hash=new(){MaxLength=64},dc=new(){Text="auto"},
        share=new(),exe=new(),localManifest=new(),spool=new(),output=new(){IsReadOnly=true};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly Button prepare=new(){Content="Prepare plan"},server=new(){Content="Server setup..."},
        client=new(){Content="Client setup..."},close=new(){Content="Close"};
    private readonly StackPanel form=new();
    private bool busy;
    private string exportedPath="";
    internal ProfileReportingWindow(string manifestPath,string pin,string reportShare)
    {
        Title="BIOS profile reporting setup";Width=750;Height=650;MinWidth=500;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        manifest.Text=manifestPath;hash.Text=pin;share.Text=reportShare.StartsWith(@"\\")?reportShare:"";
        var root=new DockPanel{Margin=new Thickness(14)};
        form.Children.Add(new TextBlock{Text="Prepare profile reporting",FontSize=22,FontWeight=FontWeights.SemiBold});
        form.Children.Add(new TextBlock{Text="Resolve current AD computer accounts and export a pinned reporting-only task and share plan. Server and client setup require independently reviewed hashes. No BIOS writes.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,8)});
        var chooseManifest=new Button{Content="Select..."};
        chooseManifest.Click+=(_,_)=>{var picker=new OpenFileDialog{Filter="Fleet manifest (*.json)|*.json",CheckFileExists=true};if(picker.ShowDialog(this)==true){hash.Clear();manifest.Text=picker.FileName;}};
        Field(form,"Approved manifest",manifest,chooseManifest);
        Field(form,"Independent manifest SHA-256",hash);
        Field(form,"Domain controller (auto or FQDN)",dc);
        Field(form,"Dedicated report share (UNC FQDN)",share);
        Field(form,"Protected local CLI path",exe);
        Field(form,"Protected local manifest path",localManifest);
        Field(form,"Dedicated protected local spool",spool);
        var select=new Button{Content="Select folder..."};
        select.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Choose existing empty export folder"};if(picker.ShowDialog(this)==true)output.Text=picker.FolderName;};
        Field(form,"Export folder",output,select);
        var footer=new StackPanel();
        var actions=new WrapPanel();
        foreach(var b in new[]{prepare,server,client,close}){b.Padding=new Thickness(10,5,10,5);b.Margin=new Thickness(0,4,6,4);actions.Children.Add(b);}
        footer.Children.Add(status);footer.Children.Add(actions);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        root.Children.Add(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        foreach(var field in new[]{manifest,hash,dc,share,exe,localManifest,spool,output})
            field.TextChanged+=(_,_)=>{exportedPath="";Update();};
        prepare.Click+=async(_,_)=>await PrepareAsync();
        server.Click+=(_,_)=>{if(!busy)new FirmwareInfrastructureWindow(true,exportedPath){Owner=this}.ShowDialog();};
        client.Click+=(_,_)=>{if(!busy)new FirmwareClientSetupWindow(true,exportedPath){Owner=this}.ShowDialog();};
        close.Click+=(_,_)=>Close();Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        status.Text="Prepare a plan or open local server/client setup with a previously reviewed plan.";
        Update();
    }
    private static void Field(Panel parent,string label,TextBox field,Button? button=null)
    {
        parent.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,3,0,2)});
        var row=new DockPanel{Margin=new Thickness(0,0,0,4)};
        if(button is not null){button.Padding=new Thickness(8,3,8,3);DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);}
        row.Children.Add(field);parent.Children.Add(row);
    }
    private void Update()
    {
        form.IsEnabled=!busy;close.IsEnabled=server.IsEnabled=client.IsEnabled=!busy;
        prepare.IsEnabled=!busy&&manifest.Text.Length>0&&WimReadiness.IsSha256(hash.Text.Trim())&&
            new[]{dc,share,exe,localManifest,spool,output}.All(x=>x.Text.Trim().Length>0);
    }
    private async Task PrepareAsync()
    {
        if(!prepare.IsEnabled)return;
        string path=manifest.Text,pin=hash.Text.Trim(),controller=dc.Text.Trim(),unc=share.Text.Trim(),
            binary=exe.Text.Trim(),local=localManifest.Text.Trim(),queue=spool.Text.Trim(),folder=output.Text;
        busy=true;exportedPath="";Update();status.Text="Resolving AD accounts and preparing reporting artifacts...";
        try
        {
            var result=await Task.Run(()=>{
                var plan=ActiveDirectoryInventory.PrepareProfileReporting(path,pin,controller,unc,binary,local,queue);
                string digest=ProfileReportingPlanner.Export(folder,plan,DateTimeOffset.UtcNow);
                return (Plan:plan,Digest:digest);
            });
            exportedPath=Path.Combine(folder,"ProfileReportingPlan.json");
            status.Text=$"Prepared {result.Plan.Folders.Length} computers. SHA-256: {result.Digest}. Independently review the export before setup.";
        }
        catch(Exception ex){status.Text="Preparation failed: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
