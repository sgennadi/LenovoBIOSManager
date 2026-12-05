using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using LenovoBiosManager.Core;

namespace LenovoBiosManager.Gui;

internal sealed class ComparisonWindow : Window
{
    public ComparisonWindow(ComparisonReport report)
    {
        Title = "BIOS profile comparison (read only)";
        Width = 850; Height = 580; MinWidth = 540; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(14) };
        var header = new TextBlock
        {
            Text = $"Reference: {report.ReferenceModel} / {report.ReferenceBios}\nCurrent: {report.CurrentModel} / {report.CurrentBios}\nMatching: {report.MatchingSettings} | Differences: {report.Differences.Length}\n{(report.Compliant ? "Match" : "Review required")}\n{string.Join("\n",report.Warnings)}",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12)
        };
        DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
        var export = new Button { Content = "Export report", Padding = new Thickness(12,5,12,5), Margin = new Thickness(0,0,8,0) };
        export.Click += (_,_) =>
        {
            var dialog = new SaveFileDialog { Filter = "JSON report (*.json)|*.json", FileName = $"BIOS-Comparison-{DateTime.Now:yyyyMMdd-HHmmss}.json" };
            if (dialog.ShowDialog(this)!=true) return;
            try
            {
                using var stream = new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(stream,report,ProfileComparison.ReportJson);
                stream.Flush(true);
                MessageBox.Show(this,"Report exported.","Comparison");
            }
            catch (Exception ex) { MessageBox.Show(this,$"Export failed: {ex.Message}","Comparison",MessageBoxButton.OK,MessageBoxImage.Warning); }
        };
        var close = new Button { Content = "Close", Padding = new Thickness(12,5,12,5), IsCancel = true };
        close.Click += (_,_) => Close();
        footer.Children.Add(export); footer.Children.Add(close);
        DockPanel.SetDock(footer,Dock.Bottom); root.Children.Add(footer);
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = true, CanUserAddRows = false, ItemsSource = report.Differences };
        root.Children.Add(grid);
        Content = root;
    }
}
