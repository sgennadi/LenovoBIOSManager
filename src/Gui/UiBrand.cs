using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal static class UiBrand
{
    internal static string Version=>ApplicationUpdates.CurrentVersion(typeof(UiBrand).Assembly);
    private static ImageSource? icon;
    internal static ImageSource Icon
    {
        get
        {
            if(icon is not null)return icon;
            var decoder=BitmapDecoder.Create(new Uri("pack://application:,,,/LenovoBIOSManager;component/Assets/LenovoBIOSManager.ico",
                UriKind.Absolute),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            var frame=decoder.Frames.OrderBy(f=>Math.Abs(f.PixelWidth-48)).First();
            frame.Freeze();return icon=frame;
        }
    }
    internal static void IconButton(Button button,string glyph,string? label=null)
    {
        label??=button.Content as string;
        if(label is null)return;
        var content=new StackPanel{Orientation=Orientation.Horizontal};
        content.Children.Add(new TextBlock{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),
            FontSize=14,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,7,0)});
        content.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
        System.Windows.Automation.AutomationProperties.SetName(button,label);
        button.Content=content;
    }
}
