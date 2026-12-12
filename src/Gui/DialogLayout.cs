using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace LenovoBiosManager.Gui;

// Common window typography and first-open bounds, without replacing Fluent
// control templates or changing dialog actions, bindings or confirmation rules.
internal static class DialogLayout
{
    private static readonly FontFamily UiFont=new("Segoe UI");
    private static readonly DependencyProperty InitializedProperty=DependencyProperty.RegisterAttached(
        "Initialized",typeof(bool),typeof(DialogLayout),new PropertyMetadata(false));

    internal static void Register()
    {
        AppPalette.Register();
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
    }

    private static void OnLoaded(object sender,RoutedEventArgs e)
    {
        if(sender is not Window window||!ReferenceEquals(e.OriginalSource,window)||
            (bool)window.GetValue(InitializedProperty))return;
        window.SetValue(InitializedProperty,true);
        if(window.Icon is null)window.Icon=UiBrand.Icon;
        string suffix=" | "+UiBrand.Version;
        if(!window.Title.EndsWith(suffix,StringComparison.Ordinal))window.Title+=suffix;
        if(window.ReadLocalValue(Control.FontFamilyProperty)==DependencyProperty.UnsetValue)
            window.SetCurrentValue(Control.FontFamilyProperty,UiFont);
        if(window.ReadLocalValue(Control.FontSizeProperty)==DependencyProperty.UnsetValue)
            window.SetCurrentValue(Control.FontSizeProperty,13d);
        window.SetCurrentValue(FrameworkElement.UseLayoutRoundingProperty,true);
        window.SetCurrentValue(UIElement.SnapsToDevicePixelsProperty,true);
        // Main workspaces and dialogs must support edge resizing and maximize.
        // Fixed-size confirmation/message boxes are not application windows.
        if(window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize)
            window.SetCurrentValue(Window.ResizeModeProperty,ResizeMode.CanResize);
        window.SetCurrentValue(Window.SizeToContentProperty,SizeToContent.Manual);
        FitInitialWindow(window);
    }

    private static void FitInitialWindow(Window window)
    {
        if(window.WindowState!=WindowState.Normal)return;
        try
        {
            nint hwnd=new WindowInteropHelper(window).Handle;
            if(hwnd==0)return;
            nint monitor=MonitorFromWindow(hwnd,2);
            if(monitor==0)return;
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            if(!GetMonitorInfo(monitor,ref info))return;
            var dpi=VisualTreeHelper.GetDpi(window);
            double width=(info.Work.Right-info.Work.Left)/dpi.DpiScaleX-16;
            double height=(info.Work.Bottom-info.Work.Top)/dpi.DpiScaleY-16;
            if(width<240||height<200)return;
            // Initial size only. Do not impose permanent max bounds when the
            // user moves or resizes the window on another monitor.
            if(window.MinWidth>width)window.MinWidth=width;
            if(window.MinHeight>height)window.MinHeight=height;
            if(window.ActualWidth>width||window.Width>width)window.Width=width;
            if(window.ActualHeight>height||window.Height>height)window.Height=height;
        }
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or ExternalException)
        {
            // Preserve the original window layout if the monitor is unavailable.
        }
    }

    // Keep the result pane and the existing action bar visible on small/high-DPI
    // displays. The original form is scrollable and all controls stay reachable.
    internal static ScrollViewer TopForm(Window owner,FrameworkElement content,double limit=350)
    {
        var scroll=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        void Resize()
        {
            double height=owner.ActualHeight>0?owner.ActualHeight:owner.Height;
            if(!double.IsFinite(height)||height<=0)height=600;
            scroll.MaxHeight=Math.Max(90,Math.Min(Math.Max(limit,height*0.48),(height-80)*0.60));
        }
        owner.SizeChanged+=(_,_)=>Resize();
        Resize();return scroll;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo{public int Size;public Rect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll",ExactSpelling=true)]
    private static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
}
