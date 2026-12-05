using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class PasswordManagerWindow : Window
{
    private readonly PasswordBox current=new(){MaxLength=64},replacement=new(){MaxLength=64},repeat=new(){MaxLength=64};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
    private readonly Button apply=new(){Content="Change existing SVP",Padding=new Thickness(12,6,12,6),IsEnabled=false,Margin=new Thickness(0,0,8,0)};
    private readonly Button close=new(){Content="Close",IsCancel=true,Padding=new Thickness(12,6,12,6)};
    private PasswordRotationStatus? capability;
    private bool busy,attempted;
    public bool WriteAttempted=>attempted;
    public PasswordManagerWindow()
    {
        Title="BIOS Password Manager — test pilot";
        Width=610;Height=475;MinWidth=440;MinHeight=390;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new StackPanel{Margin=new Thickness(18)};
        panel=root;
        root.Children.Add(new TextBlock{Text="Supervisor password",FontSize=22,FontWeight=FontWeights.SemiBold});
        root.Children.Add(new TextBlock{Text="Change only an existing, known SVP. No initial setup, clearing, recovery or disk password operations. Test hardware only. Passwords are not saved or logged; WMI requires temporary cleartext in memory.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,10)});
        root.Children.Add(status);
        Add("Current supervisor password",current);
        Add("New supervisor password",replacement);
        Add("Confirm new password",repeat);
        var row=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        row.Children.Add(apply);row.Children.Add(close);root.Children.Add(row);
        Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        foreach(var p in new[]{current,replacement,repeat})p.PasswordChanged+=(_,_)=>Update();
        apply.Click+=async(_,_)=>await RotateAsync();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;else Clear();};
        Loaded+=async(_,_)=>{
            busy=true;Update();status.Text="Detecting password interface...";
            try
            {
                capability=await Task.Run(PasswordManager.Inspect);
                status.Text=$"{capability.Family} | {capability.Mode}\n{capability.Detail}"+
                    (WmiProvider.IsAdministrator()?"":"\nRun as administrator to change.");
            }
            catch(Exception){status.Text="Password interface could not be inspected.";}
            finally{busy=false;Update();}
        };
    }
    private void Add(string label,PasswordBox input)
    {
        panel!.Children.Add(new TextBlock{Text=label});
        input.Margin=new Thickness(0,4,0,8);panel.Children.Add(input);
    }
    private StackPanel? panel;
    private void Clear(){current.Clear();replacement.Clear();repeat.Clear();}
    private void Update()
    {
        bool enabled=!busy&&!attempted&&capability?.Eligible==true&&WmiProvider.IsAdministrator();
        current.IsEnabled=replacement.IsEnabled=repeat.IsEnabled=enabled;
        apply.IsEnabled=enabled;
        close.IsEnabled=!busy;
    }
    private async Task RotateAsync()
    {
        if(!apply.IsEnabled||capability is null)return;
        string old=current.Password,newValue=replacement.Password,confirmation=repeat.Password;
        string? error=PasswordRotation.Validate(capability,old,newValue);
        if(error is not null||newValue!=confirmation)
        {status.Text=error??"New passwords do not match.";Clear();return;}
        if(MessageBox.Show(this,"Change the existing BIOS supervisor password on this test device? Keep both passwords securely until verified. No automatic retry or reboot.",
            "Confirm firmware password change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
        {Clear();return;}
        busy=true;attempted=true;Clear();Update();status.Text="Submitting password change...";
        try
        {
            var selected=capability;
            var result=await Task.Run(()=>PasswordManager.Rotate(selected,old,newValue));
            status.Text=$"{result.Status}: {result.Message}";
        }
        catch(Exception){status.Text="Result uncertain. Inspect firmware before retrying.";}
        finally{old=newValue=confirmation="";busy=false;Update();}
    }
}
