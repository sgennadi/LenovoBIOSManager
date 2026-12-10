using System.Windows;
using System.Windows.Controls;

namespace LenovoBiosManager.Gui;

internal sealed class BiosPasswordSessionWindow:Window
{
    private readonly ComboBox scope=new(){ItemsSource=new[]{"Global default","This computer only"},SelectedIndex=0,
        Margin=new Thickness(0,3,0,8)};
    private readonly PasswordBox password=new(){MaxLength=64,Margin=new Thickness(0,3,0,8)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    private readonly Button save=Btn("Save for session"),clear=Btn("Clear selected"),rotate=Btn("Change existing SVP..."),close=Btn("Close");
    private readonly bool deviceOnly;
    internal bool WriteAttempted{get;private set;}
    internal BiosPasswordSessionWindow(bool allowRotation=false,bool deviceOnly=false)
    {
        this.deviceOnly=deviceOnly;
        Title=deviceOnly?"Individual BIOS Password":"BIOS Password Session";
        Width=570;Height=430;MinWidth=390;MinHeight=310;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;
        var root=new DockPanel{Margin=new Thickness(16)};
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{save,clear,rotate,close})actions.Children.Add(b);
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        var form=new StackPanel();
        form.Children.Add(new TextBlock{Text=Title,FontSize=22,FontWeight=FontWeights.SemiBold});
        form.Children.Add(new TextBlock{Text="Local computer: "+Environment.MachineName,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,6)});
        form.Children.Add(new TextBlock{Text=deviceOnly?
            "Firmware authorization was not acknowledged. An incorrect password is one possible cause. Pending changes may remain. Enter an individual SVP for this computer only. It will NOT be tried now. Inspect firmware and restart as appropriate before another explicit attempt.":
            "Set a common supervisor password once, or an override for this computer. Passwords stay only in this application session. This does not set, change or verify the actual firmware password.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        scope.SelectedIndex=deviceOnly?1:0;scope.IsEnabled=!deviceOnly;
        if(!deviceOnly)
        {
            form.Children.Add(new TextBlock{Text="Password scope"});form.Children.Add(scope);
        }
        form.Children.Add(new TextBlock{Text="Existing supervisor password"});
        form.Children.Add(password);form.Children.Add(status);
        root.Children.Add(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});Content=root;
        System.Windows.Automation.AutomationProperties.SetName(password,"Session supervisor password");
        System.Windows.Automation.AutomationProperties.SetName(scope,"BIOS password scope");
        UiBrand.IconButton(save,"\uE74E");UiBrand.IconButton(clear,"\uE74D");UiBrand.IconButton(rotate,"\uE72E");
        rotate.Visibility=allowRotation&&!deviceOnly?Visibility.Visible:Visibility.Collapsed;
        clear.Visibility=deviceOnly?Visibility.Collapsed:Visibility.Visible;
        password.PasswordChanged+=(_,_)=>Update();
        scope.SelectionChanged+=(_,_)=>{password.Clear();Update();};
        save.Click+=(_,_)=>Save();
        clear.Click+=(_,_)=>{BiosPasswordSession.Clear(scope.SelectedIndex==1);password.Clear();Update();};
        rotate.Click+=(_,_)=>{
            if(!allowRotation||this.deviceOnly)return;
            password.Clear();
            var dialog=new PasswordManagerWindow(){Owner=this};dialog.ShowDialog();
            if(dialog.WriteAttempted){WriteAttempted=true;Close();}
            else Update();
        };
        close.Click+=(_,_)=>Close();
        Closing+=(_,_)=>password.Clear();
        Update();
    }
    private static Button Btn(string label)=>new(){Content=label,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private void Update()
    {
        using var secret=password.SecurePassword;
        save.IsEnabled=BiosPasswordSession.Supports("Opcode",secret);
        status.Text=BiosPasswordSession.Description+
            "\nCandidate is not verified. Supported ASCII subset, 1-64 characters. No file or registry storage.";
    }
    private void Save()
    {
        if(!save.IsEnabled)return;
        using var secret=password.SecurePassword;
        BiosPasswordSession.Set(secret,deviceOnly||scope.SelectedIndex==1);
        password.Clear();
        DialogResult=true;
    }
}
