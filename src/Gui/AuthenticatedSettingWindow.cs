using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class AuthenticatedSettingWindow:Window
{
    private readonly PasswordBox password=new(){MaxLength=64,Margin=new Thickness(0,4,0,10)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly Button apply=new(){Content="Apply with SVP",Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button close=new(){Content="Close",IsCancel=true,Padding=new Thickness(12,5,12,5)};
    private readonly Inventory approved;
    private readonly Change change;
    private readonly AuthenticatedSettingCapability capability;
    private readonly bool desktop;
    private bool busy;
    public bool WriteAttempted{get;private set;}
    public ApplyResult? Result{get;private set;}
    public AuthenticatedSettingWindow(Inventory inventory,Change proposed,bool desktop=false)
    {
        approved=inventory;change=proposed;this.desktop=desktop;
        capability=desktop?DesktopSettingPolicy.Inspect(inventory):AuthenticatedSettings.Inspect(inventory);
        Title="Apply BIOS setting with supervisor password";
        Width=570;Height=400;MinWidth=420;MinHeight=320;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new StackPanel{Margin=new Thickness(18)};
        root.Children.Add(new TextBlock{Text="Authenticated BIOS change",FontSize=20,FontWeight=FontWeights.SemiBold});
        root.Children.Add(new TextBlock{Text=$"{change.Name}\nCurrent: {change.Expected}\nNew: {change.Desired}\n{capability.Mode} — {capability.Detail}",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)});
        root.Children.Add(new TextBlock{Text="Existing supervisor password"});root.Children.Add(password);
        root.Children.Add(new TextBlock{Text="Test device only. Start from a clean reboot; close other firmware utilities. Password is not stored in files or logs. No automatic restart or retry.",TextWrapping=TextWrapping.Wrap});
        root.Children.Add(status);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        buttons.Children.Add(apply);buttons.Children.Add(close);root.Children.Add(buttons);
        Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        apply.Click+=async(_,_)=>await ApplyAsync();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;else password.Clear();};
        apply.IsEnabled=capability.Eligible&&capability.Mode!="NoPassword"&&WmiProvider.IsAdministrator()&&
            (!desktop||DesktopSettingPolicy.Validate(approved,change) is null);
    }
    private async Task ApplyAsync()
    {
        if(busy||WriteAttempted||!apply.IsEnabled)return;
        string secret=password.Password;password.Clear();
        if(!AuthenticatedSettings.SafePassword(capability,secret))
        {status.Text="Unsupported password format for this pilot.";return;}
        if(MessageBox.Show(this,"Apply this one setting using the existing SVP? A backup will be created first. No automatic reboot.",
            "Confirm authenticated change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        busy=true;WriteAttempted=true;apply.IsEnabled=password.IsEnabled=close.IsEnabled=false;
        status.Text="Revalidating and applying setting...";
        try
        {
            Result=await Task.Run(()=>desktop?AuthenticatedSettingManager.ApplyDesktop(approved,change,secret):
                AuthenticatedSettingManager.Apply(approved,change,secret));
            status.Text=Result.Status+": "+Result.Message+(Result.BackupPath is null?"":"\nBackup: "+Result.BackupPath);
        }
        catch(Exception){status.Text="Outcome uncertain; inspect firmware before retrying.";}
        finally{secret="";busy=false;close.IsEnabled=true;}
    }
}
