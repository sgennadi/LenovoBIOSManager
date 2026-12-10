using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

// Injectable only inside the GUI/test assembly; production uses native methods and confirmation.
internal sealed record SvpApplyActions(Func<bool> IsAdministrator,Func<Window,bool> Confirm,
    Func<string,ApplyResult> Apply,Action<Window>? PromptIndividual=null);

internal sealed class AuthenticatedSettingWindow:Window
{
    private readonly BiosPasswordInput password=new(){Margin=new Thickness(0,4,0,10)};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly Button apply=new(){Content="Apply with SVP",Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button close=new(){Content="Close",IsCancel=true,Padding=new Thickness(12,5,12,5)};
    private readonly Inventory approved;
    private readonly Change change;
    private readonly AuthenticatedSettingCapability capability;
    private readonly bool desktop;
    private readonly SvpApplyActions actions;
    private bool busy;
    public bool WriteAttempted{get;private set;}
    public ApplyResult? Result{get;private set;}
    public AuthenticatedSettingWindow(Inventory inventory,Change proposed,bool desktop=false):this(inventory,proposed,desktop,null){}
    internal AuthenticatedSettingWindow(Inventory inventory,Change proposed,bool desktop,SvpApplyActions? actions)
    {
        approved=inventory;change=proposed;this.desktop=desktop;
        this.actions=actions??new SvpApplyActions(WmiProvider.IsAdministrator,owner=>
            MessageBox.Show(owner,"Apply this one setting using the existing SVP? A backup will be created first. No automatic reboot.",
                "Confirm authenticated change",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes,
            secret=>desktop?AuthenticatedSettingManager.ApplyDesktop(approved,change,secret):
                AuthenticatedSettingManager.Apply(approved,change,secret));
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
        System.Windows.Automation.AutomationProperties.SetAutomationId(apply,"SubmitSvpChange");
        apply.Click+=async(_,_)=>await ApplyAsync();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;else password.Clear();};
        password.Configure(capability.Eligible?capability.Mode:null);
        apply.IsEnabled=capability.Eligible&&capability.Mode!="NoPassword"&&this.actions.IsAdministrator()&&
            (!desktop||DesktopSettingPolicy.Validate(approved,change) is null);
    }
    private async Task ApplyAsync()
    {
        if(busy||WriteAttempted||!apply.IsEnabled)return;
        using var selected=password.Take();
        if(selected is null){status.Text="Enter an individual SVP in a supported format.";return;}
        string secret=selected.Read();
        if(!AuthenticatedSettings.SafePassword(capability,secret))
        {secret="";status.Text="Unsupported password format for this pilot.";return;}
        if(!actions.Confirm(this)){secret="";return;}
        busy=true;WriteAttempted=true;apply.IsEnabled=password.IsEnabled=close.IsEnabled=false;
        status.Text="Revalidating and applying setting...";
        bool requestIndividual=false;
        try
        {
            Result=await Task.Run(()=>actions.Apply(secret));
            status.Text=Result.Status+": "+Result.Message+(Result.BackupPath is null?"":"\nBackup: "+Result.BackupPath);
            requestIndividual=Result.AuthenticationRejected||Result.Status=="AuthenticationFailed";
            if(Result.Status=="SavedPendingReboot")BiosPasswordSession.RememberManual(selected);
        }
        catch(Exception){status.Text="Outcome uncertain; inspect firmware before retrying.";}
        finally{secret="";busy=false;close.IsEnabled=true;}
        if(requestIndividual)BiosPasswordInput.RequestIndividual(this,actions.PromptIndividual);
    }
}
