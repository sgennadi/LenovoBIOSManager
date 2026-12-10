using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class DirectoryControllerWindow:Window
{
    public string? SelectedController{get;private set;}
    public DirectoryControllerWindow(DirectoryContextReport context)
    {
        Title="Domain controllers";Width=540;Height=390;MinWidth=380;MinHeight=300;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(14)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text=context.Domain??"",FontSize=20,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Selected DC: "+context.Controller+"\nClient site: "+(context.Site??"Unknown")+
            "\nOther names are directory candidates; they will be authenticated on use.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,9)});
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        var select=new Button{Content="Select",IsDefault=true,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
        var cancel=new Button{Content="Cancel",IsCancel=true,Padding=new Thickness(12,5,12,5)};
        actions.Children.Add(select);actions.Children.Add(cancel);
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        var list=new ListBox{ItemsSource=context.Controllers??[],SelectedIndex=0};
        root.Children.Add(list);Content=root;
        void Update()=>select.IsEnabled=list.SelectedItem is string value&&DirectoryInventoryPolicy.InDomain(value,context.Domain);
        list.SelectionChanged+=(_,_)=>Update();
        select.Click+=(_,_)=>{if(select.IsEnabled&&list.SelectedItem is string value){SelectedController=value;DialogResult=true;}};
        cancel.Click+=(_,_)=>Close();
        Update();
    }
}
