using System.Windows;
using System.Windows.Controls;

namespace LenovoBiosManager.Gui;

// The common password is never copied into a visible/editable PasswordBox.
// The operator can explicitly choose an individual password before applying.
internal sealed class BiosPasswordInput:StackPanel
{
    private readonly CheckBox useSession=new(){Margin=new Thickness(0,3,0,4)};
    private readonly PasswordBox manual=new(){MaxLength=64,Margin=new Thickness(0,4,0,8)};
    private readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)};
    private string? mode,remoteKey;
    internal BiosPasswordInput()
    {
        Children.Add(useSession);Children.Add(hint);Children.Add(manual);
        System.Windows.Automation.AutomationProperties.SetName(manual,"Individual supervisor password");
        useSession.Checked+=(_,_)=>Update();useSession.Unchecked+=(_,_)=>Update();
        Configure(null);
    }
    internal void Configure(string? authenticationMode,string? deviceKey=null)
    {
        mode=authenticationMode;remoteKey=deviceKey;manual.Clear();
        var source=remoteKey is null?BiosPasswordSession.Source(mode):BiosPasswordSession.RemoteSource(mode,remoteKey);
        useSession.Content=source==SvpSource.ThisComputer?"Use this computer's session SVP":"Use global session SVP";
        useSession.Visibility=source==SvpSource.None?Visibility.Collapsed:Visibility.Visible;
        useSession.IsChecked=source!=SvpSource.None;
        Update();
    }
    private void Update()
    {
        bool saved=useSession.IsChecked==true;
        if(saved)manual.Clear();
        manual.Visibility=saved?Visibility.Collapsed:Visibility.Visible;
        hint.Text=saved?"Session password will be used only after Apply and confirmation. Uncheck for an individual password.":
            "Enter this computer's existing SVP. No password is sent while editing.";
    }
    internal void Clear()=>manual.Clear();
    internal SvpLease? Take()
    {
        if(useSession.IsChecked==true)
        {
            var selected=remoteKey is null?BiosPasswordSession.Acquire(mode):BiosPasswordSession.AcquireRemote(mode,remoteKey);
            if(selected is null)Configure(mode,remoteKey);
            return selected;
        }
        using var secret=manual.SecurePassword;
        manual.Clear();
        return BiosPasswordSession.Supports(mode,secret)?new SvpLease(secret,SvpSource.Manual):null;
    }
    internal static void RequestIndividual(Window owner,Action<Window>? show=null)
    {
        BiosPasswordSession.RequireIndividual();
        if(show is not null)show(owner);
        else new BiosPasswordSessionWindow(deviceOnly:true){Owner=owner}.ShowDialog();
    }
}
