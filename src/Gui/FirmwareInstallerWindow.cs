using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class FirmwareInstallerWindow:Window
{
    private readonly bool allowLaunch;
    private readonly TextBox folder=new(),fileHash=new(){MaxLength=64},signerHash=new(){MaxLength=64};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly TextBox output=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly StackPanel fields=new();
    private readonly CheckBox reviewed=new(){Content="I verified the official Lenovo publisher, model and package prerequisites",Margin=new Thickness(0,8,0,8)};
    private readonly Button check=new(){Content="Verify package",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private readonly Button launch=new(){Content="Start Lenovo installer",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,4)};
    private readonly Button close=new(){Content="Close",IsCancel=true,Padding=new Thickness(10,5,10,5)};
    private FirmwareInstallReport? approved;
    private bool busy;
    public bool LaunchAttempted{get;private set;}
    public FirmwareInstallerWindow(bool allowLaunch)
    {
        this.allowLaunch=allowLaunch;
        Title="BIOS installer review — experimental";
        Width=810;Height=680;MinWidth=520;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        fields.Children.Add(new TextBlock{Text="BIOS installer review",FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
        fields.Children.Add(new TextBlock{Text="Test hardware only. Use a newly downloaded package in an administrator-controlled directory. Both SHA-256 pins must be independently verified, not copied blindly from the local package report. Lenovo's installer may flash or restart the computer.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        fields.Children.Add(new TextBlock{Text="Downloaded package folder"});
        var row=new DockPanel{Margin=new Thickness(0,4,0,8)};
        var browse=new Button{Content="Browse...",Margin=new Thickness(8,0,0,0),Padding=new Thickness(8,3,8,3)};
        DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(folder);fields.Children.Add(row);
        browse.Click+=(_,_)=>{var picker=new OpenFolderDialog{Title="Select downloaded package folder containing Review.json"};if(picker.ShowDialog(this)==true)folder.Text=picker.FolderName;};
        Add("Independently trusted package SHA-256",fileHash);
        Add("Independently trusted Lenovo signer certificate SHA-256",signerHash);
        fields.Children.Add(reviewed);fields.Children.Add(status);
        var scroll=DialogLayout.TopForm(this,fields);
        DockPanel.SetDock(scroll,Dock.Top);root.Children.Add(scroll);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{check,launch,close})buttons.Children.Add(b);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);root.Children.Add(output);Content=root;
        foreach(var t in new[]{folder,fileHash,signerHash})t.TextChanged+=(_,_)=>{approved=null;reviewed.IsChecked=false;Update();};
        reviewed.Checked+=(_,_)=>Update();reviewed.Unchecked+=(_,_)=>Update();
        check.Click+=async(_,_)=>await RunAsync(false);
        launch.Click+=async(_,_)=>await RunAsync(true);
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Update();
    }
    private void Add(string name,TextBox text)
    {fields.Children.Add(new TextBlock{Text=name});text.Margin=new Thickness(0,4,0,8);fields.Children.Add(text);}
    private void Update()
    {
        bool valid=!busy&&!LaunchAttempted&&WmiProvider.IsAdministrator()&&
            !string.IsNullOrWhiteSpace(folder.Text)&&WimReadiness.IsSha256(fileHash.Text.Trim())&&WimReadiness.IsSha256(signerHash.Text.Trim());
        fields.IsEnabled=!busy&&!LaunchAttempted;
        check.IsEnabled=valid;
        launch.IsEnabled=valid&&allowLaunch&&approved?.Status=="ReviewBeforeLaunch"&&reviewed.IsChecked==true;
        close.IsEnabled=!busy;
    }
    private async Task RunAsync(bool start)
    {
        if(busy||(start&&!launch.IsEnabled)||(!start&&!check.IsEnabled))return;
        string path=folder.Text.Trim(),digest=fileHash.Text.Trim(),certificate=signerHash.Text.Trim();
        var preview=approved;
        if(start&&MessageBox.Show(this,"Start the reviewed official Lenovo installer now? It may flash firmware or restart Windows. Save your work first, ensure stable power and follow all model-specific Lenovo instructions. No forced options or automatic retries.",
            "Confirm firmware installer",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        busy=true;approved=null;if(start)LaunchAttempted=true;Update();
        status.Text=start?"Repeating all checks before launching Lenovo installer...":"Checking package, catalog, signer and local hardware...";
        try
        {
            var result=await Task.Run(()=>start?FirmwareInstaller.Launch(path,digest,certificate,preview!):
                FirmwareInstaller.Inspect(path,digest,certificate));
            if(!start&&result.Status=="ReviewBeforeLaunch")approved=result;
            output.Text=JsonSerializer.Serialize(result,Codec.Json);
            status.Text=result.Status+": "+result.Message;
        }
        catch(Exception ex){status.Text="Operation outcome unavailable: "+ex.Message;}
        finally{busy=false;Update();}
    }
}
