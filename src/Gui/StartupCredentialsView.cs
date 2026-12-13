using System.Security;
using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

// Startup stays inside the main window so the updater can observe normal
// window readiness without waiting for credential entry.
internal sealed class StartupCredentialsView:UserControl
{
    private readonly TextBox domain=new(){MaxLength=253},user=new(){MaxLength=256},
        controller=new(){Text="auto",MaxLength=253};
    private readonly PasswordBox domainPassword=new(){MaxLength=1024},svp=new(){MaxLength=64};
    private readonly CheckBox useAd=new(){Content="Connect to Active Directory",IsChecked=true,FontWeight=FontWeights.SemiBold},
        useSvp=new(){Content="Use a global BIOS supervisor password",IsChecked=true,FontWeight=FontWeights.SemiBold};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)};
    private readonly Button proceed=new(){Content="Continue",IsDefault=true,Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,0,8,0)},
        skip=new(){Content="Skip all",Padding=new Thickness(14,6,14,6)};
    private readonly StackPanel adFields=new(),svpFields=new();
    private readonly Func<string,string,SecureString,string,Task<string>> connect;
    private readonly Action<SecureString> saveSvp;
    private bool completed;
    internal bool IsBusy{get;private set;}
    internal event Action<string?>? Completed;
    internal StartupCredentialsView():this((d,u,p,dc)=>Task.Run(()=>RemoteDomainSession.Connect(d,u,p,dc)),
        p=>BiosPasswordSession.Set(p,false)){}
    internal StartupCredentialsView(Func<string,string,SecureString,string,Task<string>> connect,Action<SecureString> saveSvp)
    {
        this.connect=connect;this.saveSvp=saveSvp;
        domain.Text=Environment.GetEnvironmentVariable("USERDNSDOMAIN")??"";
        var form=new StackPanel{MaxWidth=610,Margin=new Thickness(20),HorizontalAlignment=HorizontalAlignment.Stretch};
        form.Children.Add(new TextBlock{Text="Welcome to Lenovo BIOS Manager",FontSize=24,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        form.Children.Add(new TextBlock{Text="Configure either credential, both, or skip. You can enter or change them later in Settings. No passwords are saved to disk.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,16)});
        SetId(useAd,"StartupUseAd","Connect to Active Directory");form.Children.Add(useAd);
        Add(adFields,"AD DNS domain",domain,"StartupDomain");
        Add(adFields,"Domain user (user, DOMAIN\\user or UPN)",user,"StartupUser");
        Add(adFields,"AD password",domainPassword,"StartupDomainPassword");
        Add(adFields,"Domain controller (auto or FQDN)",controller,"StartupController");
        form.Children.Add(adFields);
        form.Children.Add(new Separator{Margin=new Thickness(0,8,0,12)});
        SetId(useSvp,"StartupUseSvp","Use global BIOS password");form.Children.Add(useSvp);
        Add(svpFields,"Existing BIOS supervisor password",svp,"StartupSvp");
        svpFields.Children.Add(new TextBlock{Text="Session only. This is an existing password candidate; no firmware query or change occurs here.",TextWrapping=TextWrapping.Wrap});
        form.Children.Add(svpFields);form.Children.Add(status);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,4)};
        SetId(proceed,"StartupContinue","Continue");SetId(skip,"StartupSkip","Skip all");
        buttons.Children.Add(proceed);buttons.Children.Add(skip);form.Children.Add(buttons);
        Content=new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        foreach(var input in new[]{domain,user,controller})input.TextChanged+=(_,_)=>Update();
        domainPassword.PasswordChanged+=(_,_)=>Update();svp.PasswordChanged+=(_,_)=>Update();
        useAd.Checked+=(_,_)=>Update();useAd.Unchecked+=(_,_)=>{domainPassword.Clear();Update();};
        useSvp.Checked+=(_,_)=>Update();useSvp.Unchecked+=(_,_)=>{svp.Clear();Update();};
        proceed.Click+=async(_,_)=>await ContinueAsync();
        skip.Click+=(_,_)=>{if(!IsBusy&&!completed)Finish(null);};
        Unloaded+=(_,_)=>{if(!IsBusy){domainPassword.Clear();svp.Clear();}};
        Update();
    }
    private static void SetId(DependencyObject input,string id,string label)
    {
        System.Windows.Automation.AutomationProperties.SetAutomationId(input,id);
        System.Windows.Automation.AutomationProperties.SetName(input,label);
    }
    private static void Add(Panel panel,string label,Control input,string id)
    {
        panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,6,0,2),TextWrapping=TextWrapping.Wrap});
        input.MinHeight=29;input.Margin=new Thickness(0,0,0,3);SetId(input,id,label);panel.Children.Add(input);
    }
    private void Update()
    {
        bool idle=!IsBusy&&!completed,ad=useAd.IsChecked==true,bios=useSvp.IsChecked==true;
        useAd.IsEnabled=useSvp.IsEnabled=skip.IsEnabled=idle;
        adFields.IsEnabled=idle&&ad;svpFields.IsEnabled=idle&&bios;
        using var d=domainPassword.SecurePassword;using var s=svp.SecurePassword;
        bool dc=controller.Text.Trim().Equals("auto",StringComparison.OrdinalIgnoreCase)||DirectoryInventoryPolicy.ValidFqdn(controller.Text.Trim());
        proceed.IsEnabled=idle&&(!ad||DirectoryInventoryPolicy.ValidFqdn(domain.Text.Trim())&&user.Text.Trim().Length>0&&d.Length>0&&dc)&&
            (!bios||BiosPasswordSession.Supports("Opcode",s));
        if(idle)status.Text=!proceed.IsEnabled?
            "Complete the selected credentials, or uncheck either section to skip it.":
            ad?"Continue verifies AD credentials and loads the computer list.":"Continue without an alternate AD session.";
    }
    private void Finish(string? dc)
    {
        completed=true;domainPassword.Clear();svp.Clear();Update();Completed?.Invoke(dc);
    }
    private async Task ContinueAsync()
    {
        if(!proceed.IsEnabled||IsBusy||completed)return;
        bool ad=useAd.IsChecked==true,bios=useSvp.IsChecked==true;
        string d=domain.Text.Trim(),u=user.Text.Trim(),dc=controller.Text.Trim();
        using var adSecret=domainPassword.SecurePassword;using var biosSecret=svp.SecurePassword;
        IsBusy=true;Update();status.Text=ad?"Validating AD credentials using Kerberos...":"Preparing session...";
        string? connected=null;string? error=null;
        try
        {
            if(ad)connected=await connect(d,u,adSecret,dc);
            if(bios)saveSvp(biosSecret);
        }
        catch(Exception ex){error="Session setup failed ("+ex.GetType().Name+"). Check the selected credentials, or skip the corresponding section.";}
        finally{IsBusy=false;Update();}
        if(error is not null)
        {
            domainPassword.Clear();Update();status.Text=error;return;
        }
        Finish(connected);
    }
}
