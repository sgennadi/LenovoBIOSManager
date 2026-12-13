using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LenovoBiosManager.Gui;

// Override application resources used by the Fluent templates, not Windows
// personalization. Retain native high contrast colors for accessibility.
internal static class AccentPalette
{
    private static readonly HashSet<object> owned=[];
    internal static readonly Color SelectionColor=Color.FromRgb(49,96,128);
    internal static void Apply(ResourceDictionary resources,string theme)
    {
        foreach(var key in owned)resources.Remove(key);
        owned.Clear();
        if(SystemParameters.HighContrast)return;
        bool dark=theme=="Dark"||(theme=="System"&&SystemDark());
        var accent=SelectionColor;
        var hover=Color.FromRgb(57,109,145);
        var pressed=Color.FromRgb(38,76,104);
        var light=Color.FromRgb(156,205,238);
        var text=dark?light:Color.FromRgb(30,78,112);
        void Put(object key,object value){resources[key]=value;owned.Add(key);}
        SolidColorBrush Brush(Color color){var b=new SolidColorBrush(color);b.Freeze();return b;}
        void Set(Color color,params string[] keys){foreach(string key in keys)Put(key,Brush(color));}
        Set(accent,"DataGridRowSelectedBackgroundThemeBrush","AccentFillColorDefaultBrush",
            "AccentFillColorSelectedTextBackgroundBrush","SystemFillColorAttentionBrush",
            "CheckBoxCheckBackgroundFillChecked","CheckBoxCheckBackgroundFillIndeterminate",
            "CheckBoxCheckBackgroundStrokeChecked","CheckBoxCheckBackgroundStrokeIndeterminate",
            "RadioButtonOuterEllipseCheckedStroke","RadioButtonCheckOuterEllipseCheckedFill",
            "ProgressBarForeground","ProgressRingForegroundThemeBrush","TextControlSelectionHighlightColor",
            "ListViewItemPillFillBrush","ComboBoxItemPillFillBrush","TabItemSelectedIndicatorBrush");
        Set(hover,"AccentFillColorSecondaryBrush","CheckBoxCheckBackgroundFillCheckedPointerOver",
            "CheckBoxCheckBackgroundFillIndeterminatePointerOver","CheckBoxCheckBackgroundStrokeCheckedPointerOver",
            "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver","RadioButtonOuterEllipseCheckedStrokePointerOver",
            "RadioButtonCheckOuterEllipseCheckedFillPointerOver");
        Set(pressed,"AccentFillColorTertiaryBrush","CheckBoxCheckBackgroundFillCheckedPressed",
            "CheckBoxCheckBackgroundFillIndeterminatePressed","CheckBoxCheckBackgroundStrokeCheckedPressed",
            "CheckBoxCheckBackgroundStrokeIndeterminatePressed","RadioButtonCheckOuterEllipseCheckedStrokePressed",
            "RadioButtonCheckOuterEllipseCheckedFillPressed");
        Set(Colors.White,"DataGridRowSelectedForegroundThemeBrush","TextOnAccentFillColorPrimaryBrush",
            "TextOnAccentFillColorSecondaryBrush","TextOnAccentFillColorSelectedTextBrush","CheckBoxCheckGlyphForeground",
            "CheckBoxCheckGlyphForegroundPressed","RadioButtonCheckGlyphFill");
        Set(text,"AccentTextFillColorPrimaryBrush","AccentTextFillColorSecondaryBrush","AccentTextFillColorTertiaryBrush",
            "TextBoxBorderBrushFocused","PasswordBoxBorderBrushFocused","ComboBoxBorderBrushFocused",
            "DatePickerBorderBrushFocused","TextControlBorderBrushFocused");
        Set(dark?Color.FromRgb(41,66,83):Color.FromRgb(209,226,238),
            "ListBoxItemSelectedBackgroundThemeBrush","ListBoxItemSelectedBackgroundPointerOverThemeBrush",
            "ListBoxItemSelectedBackgroundPressedThemeBrush","ListBoxItemBackgroundSelectedPressedThemeBrush");
        Put(SystemColors.HighlightBrushKey,Brush(accent));
        Put(SystemColors.HighlightTextBrushKey,Brush(Colors.White));
        Put(SystemColors.AccentColorKey,accent);Put(SystemColors.AccentColorBrushKey,Brush(accent));
        Put(SystemColors.AccentColorLight1Key,hover);Put(SystemColors.AccentColorLight1BrushKey,Brush(hover));
        Put(SystemColors.AccentColorLight2Key,light);Put(SystemColors.AccentColorLight2BrushKey,Brush(light));
        Put(SystemColors.AccentColorLight3Key,light);Put(SystemColors.AccentColorLight3BrushKey,Brush(light));
        Put(SystemColors.AccentColorDark1Key,accent);Put(SystemColors.AccentColorDark1BrushKey,Brush(accent));
        Put(SystemColors.AccentColorDark2Key,pressed);Put(SystemColors.AccentColorDark2BrushKey,Brush(pressed));
        Put(SystemColors.AccentColorDark3Key,pressed);Put(SystemColors.AccentColorDark3BrushKey,Brush(pressed));
        Put("SystemAccentColor",accent);Put("SystemAccentColorLight1",hover);
        Put("SystemAccentColorLight2",light);Put("SystemAccentColorLight3",light);
        Put("SystemAccentColorDark1",accent);Put("SystemAccentColorDark2",pressed);Put("SystemAccentColorDark3",pressed);
    }
    private static bool SystemDark()
    {
        try{return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",1) is int light&&light==0;}
        catch(Exception){return false;}
    }
}
