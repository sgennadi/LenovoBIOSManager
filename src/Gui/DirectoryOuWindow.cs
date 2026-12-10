using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;
using LenovoBiosManager.Windows;

namespace LenovoBiosManager.Gui;

internal sealed class DirectoryOuWindow:Window
{
    private sealed class Branch(string dn,int depth)
    {
        public string Dn{get;}=dn;
        public int Depth{get;}=depth;
        public bool Loaded;
    }
    private const int MaxNodes=3000,MaxDepth=32;
    private readonly string controller,namingContext;
    private readonly Func<string,string,DirectoryChildrenReport> readChildren;
    private readonly TreeView tree=new();
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)};
    private readonly Button select=new(){Content="Select",Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,0)};
    private readonly Button close=new(){Content="Cancel",IsCancel=true,Padding=new Thickness(10,5,10,5)};
    private int nodeCount;
    private bool busy;
    public string? SelectedDn{get;private set;}

    public DirectoryOuWindow(string dc,string nc):this(dc,nc,(host,dn)=>ActiveDirectoryInventory.Children(host,dn)){}
    internal DirectoryOuWindow(string dc,string nc,Func<string,string,DirectoryChildrenReport> readChildren)
    {
        controller=dc;namingContext=nc;this.readChildren=readChildren;
        Title="Browse Active Directory";Width=690;Height=580;MinWidth=420;MinHeight=340;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(14)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text=DirectoryInventoryPolicy.DomainFromDn(nc)??nc,FontSize=20,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text="Expand a branch to retrieve only its immediate children. Select the scope for computer search.",TextWrapping=TextWrapping.Wrap});
        head.Children.Add(status);DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        actions.Children.Add(select);actions.Children.Add(close);
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        root.Children.Add(tree);Content=root;
        var domain=MakeNode(DirectoryInventoryPolicy.DomainFromDn(nc)??nc,nc,0);
        tree.Items.Add(domain);
        tree.SelectedItemChanged+=(_,_)=>Update();
        select.Click+=(_,_)=>{
            if(!busy&&tree.SelectedItem is TreeViewItem item&&item.Tag is Branch branch)
            {SelectedDn=branch.Dn;DialogResult=true;}
        };
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        // Initial selection is local UI state; no automatic directory read.
        domain.IsSelected=true;
        status.Text="Select this scope without reading it, or expand a branch to load children.";
        Update();
    }

    private TreeViewItem MakeNode(string name,string dn,int depth)
    {
        nodeCount++;
        var item=new TreeViewItem{Header=name,Tag=new Branch(dn,depth),ToolTip=dn};
        if(depth<MaxDepth)
        {
            item.Items.Add("Expand to load");
            item.Expanded+=async(_,e)=>{
                if(!ReferenceEquals(e.OriginalSource,item))return;
                e.Handled=true;
                if(item.Tag is Branch branch&&!branch.Loaded&&!busy)await ExpandAsync(item,branch);
            };
        }
        return item;
    }

    private void Update()
    {
        tree.IsEnabled=!busy;close.IsEnabled=!busy;
        select.IsEnabled=!busy&&tree.SelectedItem is TreeViewItem item&&item.Tag is Branch;
    }

    private async Task ExpandAsync(TreeViewItem item,Branch branch)
    {
        busy=true;status.Text="Reading child containers...";Update();
        try
        {
            var result=await Task.Run(()=>readChildren(controller,branch.Dn));
            if(result.Status is not ("Complete" or "Partial"))
            {
                status.Text=result.Message;
                item.IsExpanded=false;
                return;
            }
            if(result.BaseDn!=branch.Dn||!string.Equals(result.Domain,DirectoryInventoryPolicy.DomainFromDn(namingContext),StringComparison.OrdinalIgnoreCase))
            {
                status.Text="Directory scope changed. Reopen the browser.";
                item.IsExpanded=false;
                return;
            }
            var children=result.Children??[];
            item.Items.Clear();branch.Loaded=true;
            int added=0;
            foreach(var child in children)
            {
                if(nodeCount>=MaxNodes)break;
                if(!DirectoryNavigation.ValidNode(child,branch.Dn,namingContext))continue;
                item.Items.Add(MakeNode(child.Name+(child.Kind=="Container"?" [container]":""),child.DistinguishedName,branch.Depth+1));added++;
            }
            status.Text=(result.Status=="Partial"||added<children.Length?"Partial branch. ":"")+
                added+" child entries. Select a scope; manual DN entry remains available.";
        }
        catch(Exception ex){status.Text=ex.GetType().Name+": "+ex.Message;item.IsExpanded=false;}
        finally{busy=false;Update();}
    }
}
