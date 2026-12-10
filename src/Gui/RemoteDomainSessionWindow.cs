using System.Security;
using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class RemoteDomainSessionWindow:Window
{
    private readonly TextBox domain=new(){MaxLength=253},user=new(){MaxLength=256},
        controller=new(){Text="auto",MaxLength=253};
    private readonly PasswordBox password=new(){MaxLength=1024};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)};
    private readonly Button connect=Btn("Connect"),clear=Btn("Use Windows credentials"),close=Btn("Close");
    private readonly StackPanel fields=new();
    private bool busy;
    internal string? ConnectedController{get;private set;}
    public RemoteDomainSessionWindow()
    {
        Title="Domain Session";Width=570;Height=490;MinWidth=390;MinHeight=330;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;UseLayoutRounding=true;
        var existing=RemoteDomainSession.Account;
        domain.Text=existing?.Domain??Environment.GetEnvironmentVariable("USERDNSDOMAIN")??"";
        user.Text=existing?.Login??"";
        var root=new Grid{Margin=new Thickness(16)};
        root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        fields.Children.Add(new TextBlock{Text="Domain Session",FontSize=24,FontWeight=FontWeights.SemiBold});
        fields.Children.Add(new TextBlock{Text="One session for AD and remote BIOS inventory. Password is not saved. Local BIOS, Windows logon and SYSTEM task identity remain unchanged.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,10)});
        Add("AD DNS domain",domain);Add("Domain user (user, DOMAIN\\user or UPN)",user);
        Add("Password",password);Add("Domain controller (auto or FQDN)",controller);
        fields.Children.Add(status);
        root.Children.Add(new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        foreach(var b in new[]{connect,clear,close})actions.Children.Add(b);
        Grid.SetRow(actions,1);root.Children.Add(actions);Content=root;
        UiBrand.IconButton(connect,"\uE77B");UiBrand.IconButton(clear,"\uE8FA");
        domain.TextChanged+=(_,_)=>Update();user.TextChanged+=(_,_)=>Update();
        controller.TextChanged+=(_,_)=>Update();password.PasswordChanged+=(_,_)=>Update();
        connect.Click+=async(_,_)=>await ConnectAsync();
        clear.Click+=(_,_)=>{if(!busy){RemoteDomainSession.Clear();password.Clear();DialogResult=true;}};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;else password.Clear();};
        status.Text=RemoteDomainSession.Description+". Connect validates the selected account with Kerberos LDAP.";
        Update();
    }
    private static Button Btn(string text)=>new(){Content=text,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,6,4)};
    private void Add(string label,FrameworkElement input)
    {
        fields.Children.Add(new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,3)});
        input.Margin=new Thickness(0,0,0,8);
        System.Windows.Automation.AutomationProperties.SetName(input,label);
        fields.Children.Add(input);
    }
    private void Update()
    {
        fields.IsEnabled=!busy;clear.IsEnabled=close.IsEnabled=!busy;
        using var entered=password.SecurePassword;
        connect.IsEnabled=!busy&&entered.Length>0&&DirectoryInventoryPolicy.ValidFqdn(domain.Text.Trim())&&
            user.Text.Trim().Length>0&&(controller.Text.Trim().Equals("auto",StringComparison.OrdinalIgnoreCase)||
                DirectoryInventoryPolicy.ValidFqdn(controller.Text.Trim()));
    }
    private async Task ConnectAsync()
    {
        if(busy||!connect.IsEnabled)return;
        string d=domain.Text.Trim(),u=user.Text.Trim(),dc=controller.Text.Trim();
        using SecureString entered=password.SecurePassword;
        busy=true;password.Clear();Update();
        status.Text="Authenticating to the selected domain using Kerberos LDAP...";
        bool success=false;
        try
        {
            string selected=await Task.Run(()=>RemoteDomainSession.Connect(d,u,entered,dc));
            ConnectedController=selected;
            status.Text="Authenticated domain session via "+selected+". WMI permissions must still be verified.";
            success=true;
        }
        catch(Exception ex)
        {
            status.Text=ex is System.DirectoryServices.Protocols.LdapException ldap?
                "Authentication failed (LDAP "+ldap.ErrorCode+"). Check credentials and DC. Previous session unchanged.":
                "Connection failed ("+ex.GetType().Name+"). Check domain, user format and DC. Previous session unchanged.";
        }
        finally{busy=false;Update();}
        if(success)DialogResult=true;
    }
}
