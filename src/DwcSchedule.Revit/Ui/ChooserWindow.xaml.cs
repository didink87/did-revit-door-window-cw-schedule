using System.Windows;
using System.Windows.Input;
using DwcSchedule.Core;

namespace DwcSchedule.Revit.Ui;

public partial class ChooserWindow : Window
{
    public ChooserWindow(ScheduleCategory last)
    {
        InitializeComponent();
        var button = last switch
        {
            ScheduleCategory.Window => WindowButton,
            ScheduleCategory.CurtainWall => CurtainButton,
            _ => DoorButton
        };
        button.IsChecked = true;
        // Focus on the checked button: arrows change the choice and Enter confirms it.
        Loaded += (_, _) => Keyboard.Focus(button);
    }

    public ScheduleCategory Category =>
        WindowButton.IsChecked == true ? ScheduleCategory.Window
        : CurtainButton.IsChecked == true ? ScheduleCategory.CurtainWall
        : ScheduleCategory.Door;

    private void Ok(object sender, RoutedEventArgs e) => DialogResult = true;
}
