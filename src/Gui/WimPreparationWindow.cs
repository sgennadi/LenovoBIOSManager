using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class WimPreparationWindow : Window
{
    private readonly TextBox wim=new(){Margin=new Thickness(0,0,8,0)};
    private readonly TextBox sdi=new(){Margin=new Thickness(0,0,8,0)};
    private readonly TextBox destination=new(){Margin=new Thickness(0,0,8,0),Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)};
    private readonly TextBox output=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly CheckBox backup=new(){Content="Export a backup of the current system BCD (read-only)",IsChecked=true,Margin=new Thickness(0,5,0,8)};
    private readonly StackPanel fields=new();
    private readonly Button inspect=new(){Content="Inspect WIM",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,0)};
    private readonly Button prepare=new(){Content="Prepare offline",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,0)};
    private readonly Button preflight=new(){Content="Check prepared folder",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,0)};
    private readonly Button close=new(){Content="Close",IsCancel=true,Padding=new Thickness(10,4,10,4)};
    private readonly Button live=new(){Content="Live Boot...",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,0)};
    private string? lastPrepared;
    private readonly Button inspectIso=new(){Content="Inspect ISO...",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,6)};
    private readonly Button prepareIso=new(){Content="Prepare ISO...",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,6)};
    private bool busy;
    public WimPreparationWindow()
    {
        Title="WinPE / WIM Boot Manager — offline preparation";
        Width=850;Height=650;MinWidth=540;MinHeight=430;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        fields.Children.Add(new TextBlock{Text="WinPE / WIM Boot Manager",FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
        fields.Children.Add(new TextBlock{Text="Select trusted x64 WinPE files, or browse a mounted ISO. This stage copies files, validates metadata and creates an isolated BCD store. It does not schedule or reboot.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        var media=new Button{Content="Browse mounted ISO / extracted media",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,0,10)};
        media.Click+=(_,_)=>{
            var picker=new OpenFolderDialog{Title="Select mounted media root"};
            if(picker.ShowDialog(this)!=true)return;
            try{var paths=WimPreparation.MediaFiles(picker.FolderName);wim.Text=paths.Wim;sdi.Text=paths.Sdi;}
            catch(Exception ex){output.Text=ex.Message;}
        };fields.Children.Add(media);
        var isoButtons=new WrapPanel{Margin=new Thickness(0,0,0,6)};
        isoButtons.Children.Add(inspectIso);isoButtons.Children.Add(prepareIso);fields.Children.Add(isoButtons);
        inspectIso.Click+=async(_,_)=>await RunIsoAsync(false);
        prepareIso.Click+=async(_,_)=>await RunIsoAsync(true);
        inspectIso.IsEnabled=prepareIso.IsEnabled=WmiProvider.IsAdministrator();
        var network=new Button{Content="Download from FOG / HTTP(S)...",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,6),IsEnabled=WmiProvider.IsAdministrator()};
        isoButtons.Children.Add(network);
        var builder=new Button{Content="WinPE ISO Builder...",Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,8,6)};
        isoButtons.Children.Add(builder);
        builder.Click+=(_,_)=>{
            if(busy)return;
            new WinPeIsoBuilderWindow(wim.Text.Trim(),destination.Text.Trim()){Owner=this}.ShowDialog();
        };
        network.Click+=(_,_)=>{
            if(busy)return;
            var dialog=new NetworkWimWindow(destination.Text.Trim(),backup.IsChecked==true){Owner=this};
            dialog.ShowDialog();
            if(dialog.PreparedFolder is not null){lastPrepared=dialog.PreparedFolder;output.Text="Verified network media prepared: "+lastPrepared;}
        };
        AddRow("Boot WIM",wim,()=>PickFile(wim,"Windows image (*.wim)|*.wim"));
        AddRow("Boot SDI",sdi,()=>PickFile(sdi,"Boot SDI (*.sdi)|*.sdi"));
        AddRow("Local staging parent",destination,()=>{var picker=new OpenFolderDialog();if(picker.ShowDialog(this)==true)destination.Text=picker.FolderName;});
        fields.Children.Add(backup);
        var formScroll=DialogLayout.TopForm(this,fields);
        DockPanel.SetDock(formScroll,Dock.Top);root.Children.Add(formScroll);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        buttons.Children.Add(inspect);buttons.Children.Add(prepare);buttons.Children.Add(preflight);buttons.Children.Add(live);buttons.Children.Add(close);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);root.Children.Add(output);Content=root;
        inspect.Click+=async(_,_)=>await RunAsync(false);
        prepare.Click+=async(_,_)=>await RunAsync(true);
        preflight.Click+=async(_,_)=>await PreflightAsync();
        live.Click+=(_,_)=>{if(!busy)new LiveWimBootWindow(lastPrepared){Owner=this}.ShowDialog();};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        prepare.IsEnabled=WmiProvider.IsAdministrator();
        if(!prepare.IsEnabled)output.Text="Run as administrator for offline preparation. WIM metadata inspection is available without elevation.";
    }
    private void AddRow(string label,TextBox box,Action browse)
    {
        fields.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,3)});
        var row=new DockPanel{Margin=new Thickness(0,0,0,8)};
        var button=new Button{Content="Browse",Padding=new Thickness(10,4,10,4)};
        button.Click+=(_,_)=>browse();DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
        row.Children.Add(box);fields.Children.Add(row);
    }
    private void PickFile(TextBox target,string filter)
    {
        var picker=new OpenFileDialog{Filter=filter,CheckFileExists=true};
        if(picker.ShowDialog(this)==true)target.Text=picker.FileName;
    }
    private async Task PreflightAsync()
    {
        if(busy)return;
        var picker=new OpenFolderDialog{Title="Select a completed WinPE staging directory"};
        if(picker.ShowDialog(this)!=true)return;
        string folder=picker.FolderName;
        busy=true;fields.IsEnabled=false;inspect.IsEnabled=false;prepare.IsEnabled=false;preflight.IsEnabled=false;live.IsEnabled=false;close.IsEnabled=false;
        output.Text="Checking image hashes, BCD, UEFI, encryption and RAM...";
        try{var report=await Task.Run(()=>WimPreflight.Inspect(folder));output.Text=JsonSerializer.Serialize(report,Codec.Json);}
        catch(Exception ex){output.Text=ex.Message;}
        finally{busy=false;fields.IsEnabled=true;inspect.IsEnabled=true;prepare.IsEnabled=WmiProvider.IsAdministrator();preflight.IsEnabled=true;live.IsEnabled=true;close.IsEnabled=true;}
    }
    private async Task RunIsoAsync(bool copy)
    {
        if(busy||!WmiProvider.IsAdministrator())return;
        var picker=new OpenFileDialog{Title="Select a trusted Windows PE ISO",Filter="ISO image (*.iso)|*.iso",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        string iso=picker.FileName,d=destination.Text.Trim();bool export=backup.IsChecked==true;
        busy=true;fields.IsEnabled=false;inspect.IsEnabled=false;prepare.IsEnabled=false;preflight.IsEnabled=false;live.IsEnabled=false;close.IsEnabled=false;
        output.Text=copy?"Attaching ISO read-only; preparing WIM and SDI...":"Attaching ISO read-only; inspecting boot files...";
        try
        {
            object result=copy?await Task.Run(()=>IsoPreparation.PrepareAsync(iso,d,export)):
                await Task.Run(()=>IsoPreparation.Inspect(iso));
            if(result is WimPreparationResult {Status:"OfflinePrepared",Directory:not null} prepared)lastPrepared=prepared.Directory;
            output.Text=JsonSerializer.Serialize(result,Codec.Json);
        }
        catch(Exception ex){output.Text=$"{ex.GetType().Name}: {ex.Message}";}
        finally{busy=false;fields.IsEnabled=true;inspect.IsEnabled=true;prepare.IsEnabled=WmiProvider.IsAdministrator();preflight.IsEnabled=true;live.IsEnabled=true;close.IsEnabled=true;}
    }
    private async Task RunAsync(bool copy)
    {
        if(busy)return;
        string w=wim.Text.Trim(),s=sdi.Text.Trim(),d=destination.Text.Trim();
        bool export=backup.IsChecked==true;
        busy=true;fields.IsEnabled=false;inspect.IsEnabled=false;prepare.IsEnabled=false;preflight.IsEnabled=false;live.IsEnabled=false;close.IsEnabled=false;
        output.Text=copy?"Preparing and hashing files. Large WIMs may take time...":"Reading WIM metadata...";
        try
        {
            object result=copy?await Task.Run(()=>WimPreparation.PrepareAsync(w,s,d,export)):
                await Task.Run(()=>WimReader.Inspect(w));
            if(result is WimPreparationResult {Status:"OfflinePrepared",Directory:not null} prepared)lastPrepared=prepared.Directory;
            output.Text=JsonSerializer.Serialize(result,Codec.Json);
        }
        catch(Exception ex){output.Text=$"{ex.GetType().Name}: {ex.Message}";}
        finally{busy=false;fields.IsEnabled=true;inspect.IsEnabled=true;prepare.IsEnabled=WmiProvider.IsAdministrator();preflight.IsEnabled=true;live.IsEnabled=true;close.IsEnabled=true;}
    }
}
