using System.Windows;
using System.Windows.Media;

namespace LenovoBiosManager.Gui;

// Application-only blue/slate palette. Keep Fluent control templates, focus
// behavior and OS high-contrast colors; do not change Windows accent settings.
internal static class AppPalette
{
    internal static readonly Color Selection=Color.FromRgb(49,92,133);
    private static readonly HashSet<object> owned=[];
    private static bool registered;
    internal static void Register()
    {
        if(registered)return;
        registered=true;
        SystemParameters.StaticPropertyChanged+=(_,args)=>{
            if(args.PropertyName==nameof(SystemParameters.HighContrast)&&Application.Current is Application app)
                app.Dispatcher.BeginInvoke(new Action(Apply));
        };
    }
    internal static void Apply()
    {
        if(Application.Current is not Application app)return;
        var resources=app.Resources;
        foreach(object key in owned)resources.Remove(key);
        owned.Clear();
        if(SystemParameters.HighContrast)return;
        var accent=Color.FromRgb(56,105,153);
        var hover=Color.FromRgb(66,117,165);
        var pressed=Color.FromRgb(41,81,119);
        var white=Colors.White;
        // Text accents need a lighter shade on dark surfaces. The chosen
        // theme's existing text brush is only inspected, never replaced.
        bool dark=app.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush text&&
            (text.Color.R+text.Color.G+text.Color.B)>384;
        var textAccent=dark?Color.FromRgb(158,201,239):Color.FromRgb(42,85,126);
        void Put(object key,object value){resources[key]=value;owned.Add(key);}
        void Brush(object key,Color color)
        {
            var brush=new SolidColorBrush(color);brush.Freeze();Put(key,brush);
        }
        foreach(var (key,color) in new (object,Color)[]{
            (SystemColors.HighlightBrushKey,Selection),(SystemColors.HighlightTextBrushKey,white),
            (SystemColors.InactiveSelectionHighlightBrushKey,Selection),(SystemColors.InactiveSelectionHighlightTextBrushKey,white),
            (SystemColors.AccentColorBrushKey,accent),(SystemColors.AccentColorDark1BrushKey,pressed),
            (SystemColors.AccentColorDark2BrushKey,pressed),(SystemColors.AccentColorDark3BrushKey,pressed),
            (SystemColors.AccentColorLight1BrushKey,hover),(SystemColors.AccentColorLight2BrushKey,hover),(SystemColors.AccentColorLight3BrushKey,hover)
        })Brush(key,color);
        foreach(var (key,color) in new (object,Color)[]{
            (SystemColors.HighlightColorKey,Selection),(SystemColors.HighlightTextColorKey,white),
            (SystemColors.AccentColorKey,accent),(SystemColors.AccentColorDark1Key,pressed),(SystemColors.AccentColorDark2Key,pressed),
            (SystemColors.AccentColorDark3Key,pressed),(SystemColors.AccentColorLight1Key,hover),(SystemColors.AccentColorLight2Key,hover),
            (SystemColors.AccentColorLight3Key,hover)
        })Put(key,color);
        foreach(string key in new[]{"SystemAccentColor","SystemAccentColorDark1","SystemAccentColorDark2","SystemAccentColorDark3",
            "SystemAccentColorLight1","SystemAccentColorLight2","SystemAccentColorLight3"})Put(key,accent);
        foreach(string key in new[]{"DataGridRowSelectedBackgroundThemeBrush","AccentFillColorSelectedTextBackgroundBrush",
            "ListBoxItemSelectedBackgroundThemeBrush","TextControlSelectionHighlightColor"})Brush(key,Selection);
        foreach(string key in new[]{"DataGridRowSelectedForegroundThemeBrush","ListBoxItemSelectedForegroundThemeBrush",
            "TextOnAccentFillColorPrimaryBrush","TextOnAccentFillColorSelectedTextBrush","AccentButtonForeground",
            "AccentButtonForegroundPointerOver","AccentButtonForegroundPressed","CheckBoxCheckGlyphForeground",
            "CheckBoxCheckGlyphForegroundPressed","RadioButtonCheckGlyphFill","ToggleButtonForegroundChecked","ToggleButtonForegroundCheckedPressed"})Brush(key,white);
        foreach(string key in new[]{"AccentFillColorDefaultBrush","AccentButtonBackground","SystemFillColorAttentionBrush",
            "ProgressBarForeground","ProgressRingForegroundThemeBrush","ComboBoxItemPillFillBrush","ComboBoxBorderBrushFocused",
            "TextControlFocusedBorderBrush","DatePickerBorderBrushFocused","CalendarViewSelectedBackground","CalendarViewSelectedBorderBrush",
            "CalendarViewTodayBackground","TreeViewItemSelectionIndicatorForeground","RadioButtonOuterEllipseCheckedStroke",
            "RadioButtonOuterEllipseCheckedFill","ToggleButtonBackgroundChecked","ToggleSwitchStrokeOn","ToggleSwitchFillOn"})Brush(key,accent);
        foreach(string prefix in new[]{"CheckBoxCheckBackgroundFillChecked","CheckBoxCheckBackgroundStrokeChecked",
            "CheckBoxCheckBackgroundFillIndeterminate","CheckBoxCheckBackgroundStrokeIndeterminate",
            "AccentButtonBackground","ToggleButtonBackgroundChecked"})
        {
            Brush(prefix,accent);Brush(prefix+"PointerOver",hover);Brush(prefix+"Pressed",pressed);
        }
        foreach(string key in new[]{"AccentTextFillColorPrimaryBrush","AccentTextFillColorSecondaryBrush","AccentTextFillColorTertiaryBrush",
            "HyperlinkForeground","HyperlinkForegroundPointerOver","HyperlinkForegroundPressed"})Brush(key,textAccent);
        Brush("AccentFillColorSecondaryBrush",hover);Brush("AccentFillColorTertiaryBrush",pressed);
        Brush("ListBoxItemSelectedBackgroundPointerOverThemeBrush",hover);Brush("ListBoxItemSelectedBackgroundPressedThemeBrush",pressed);
        Brush("RadioButtonOuterEllipseCheckedStrokePointerOver",hover);Brush("RadioButtonCheckOuterEllipseCheckedFillPointerOver",hover);
        Brush("RadioButtonCheckOuterEllipseCheckedFillPressed",pressed);Brush("RadioButtonCheckOuterEllipseCheckedStrokePressed",pressed);
    }
}
