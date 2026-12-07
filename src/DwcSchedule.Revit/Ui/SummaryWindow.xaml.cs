using System.Windows;

namespace DwcSchedule.Revit.Ui;

/// <summary>A scrollable report: the lists can be far too long for a task dialog.</summary>
public partial class SummaryWindow : Window
{
    public SummaryWindow(string text)
    {
        InitializeComponent();
        Body.Text = text;
    }
}
