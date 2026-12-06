using Avalonia.Controls;
using Avalonia.Interactivity;

namespace UAM.Desktop.Views;

/// <summary>
/// Shows where the previous run wrote its crash report. The path sits in a
/// read-only text box so it can be selected and copied without a clipboard
/// dependency.
/// </summary>
public partial class CrashReportWindow : Window
{
    // The parameterless constructor is also what the XAML runtime loader needs.
    public CrashReportWindow()
    {
        InitializeComponent();
    }

    public CrashReportWindow(string reportPath)
        : this()
    {
        ReportPathBox.Text = reportPath;
    }

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
