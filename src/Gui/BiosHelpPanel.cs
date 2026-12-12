using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

// View-only help; the supplied options must come from the current inventory or
// an explicit selection query. The catalog never populates the write ComboBox.
internal sealed class BiosHelpPanel:UserControl
{
    private readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,3)};
    private readonly TextBlock selection=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,3)};
    private readonly TextBox meanings=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=140};
    private readonly Expander details=new(){Header="Value meanings / reference",Margin=new Thickness(0,2,0,4)};
    private readonly Button reference=new(){Content="Lenovo BIOS Settings Dictionary",HorizontalAlignment=HorizontalAlignment.Left,
        Padding=new Thickness(7,3,7,3),Margin=new Thickness(0,3,0,0)};
    private string source=BiosSettingHelp.Reference;
    internal string DescriptionText=>summary.Text;
    internal string ValueMeaningsText=>meanings.Text;
    internal string SelectedMeaningText=>selection.Text;

    internal BiosHelpPanel()
    {
        var panel=new StackPanel();
        panel.Children.Add(new ScrollViewer{Content=summary,MaxHeight=70,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        panel.Children.Add(selection);
        var content=new StackPanel();content.Children.Add(meanings);content.Children.Add(reference);
        details.Content=content;panel.Children.Add(details);Content=panel;
        System.Windows.Automation.AutomationProperties.SetAutomationId(summary,"BiosSettingDescription");
        System.Windows.Automation.AutomationProperties.SetAutomationId(meanings,"BiosValueMeanings");
        System.Windows.Automation.AutomationProperties.SetAutomationId(selection,"BiosSelectedValueDescription");
        reference.Click+=(_,_)=>{
            try{Process.Start(new ProcessStartInfo(source){UseShellExecute=true});}
            catch(Exception){reference.ToolTip="Could not open the reference. "+source;}
        };
        Visibility=Visibility.Collapsed;
    }
    private static string Brief(string value)=>value.Length<=180?value:value[..180]+"...";
    internal void Present(Setting? setting,IEnumerable<string> options,string? chosen,bool remote=false)
    {
        if(setting is null){Visibility=Visibility.Collapsed;summary.Text=selection.Text=meanings.Text="";details.IsExpanded=false;return;}
        Visibility=Visibility.Visible;
        var entry=BiosSettingHelp.Find(setting.Name);
        source=entry?.Source??BiosSettingHelp.Reference;
        reference.ToolTip=source;
        string value=setting.DisplayValue;
        summary.Text=(entry is null?"No verified setting-specific description in the built-in help.":entry.Category+" - "+entry.Description)+
            "\nCurrent: "+Brief(value)+" - "+BiosSettingHelp.Meaning(setting.Name,value);
        selection.Text=chosen is null?"":"Selected: "+Brief(chosen)+" - "+BiosSettingHelp.Meaning(setting.Name,chosen);
        selection.Visibility=chosen is null?Visibility.Collapsed:Visibility.Visible;
        var available=options.Distinct(StringComparer.Ordinal).Take(128).ToArray();
        meanings.Text=available.Length==0?
            (remote?"No embedded options reported. This remote view does not query additional values.":"No options currently reported. Open the value list if the firmware selection API is available."):
            string.Join(Environment.NewLine,available.Select(v=>Brief(v)+" - "+BiosSettingHelp.Meaning(setting.Name,v)));
        meanings.Text+="\n\nHelp is advisory. Confirm the exact model and BIOS version; only reported choices and existing write checks govern changes.";
    }
}
