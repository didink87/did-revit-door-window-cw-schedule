using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DwcSchedule.Core;
using Microsoft.Win32;

namespace DwcSchedule.Revit.Ui;

public sealed record Choice(object Value, string Text);

/// <summary>The choices of a run. It only edits the view model; the model is untouched until the caller builds.</summary>
public partial class ScheduleWindow : Window
{
    private const string SettingsFilter = "Settings (*.json)|*.json|All files (*.*)|*.*";

    private readonly ScheduleViewModel _vm;
    // The field the label box is editing: the selection may already have moved on when the box loses focus.
    private string? _labelKey;

    public ScheduleWindow(ScheduleViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        var category = vm.Category == ScheduleCategory.CurtainWall ? "Curtain Wall" : vm.Category.ToString();
        Title = $"DID Schedule - {category}";
        SourceBox.ItemsSource = new[] { new Choice(MarkSource.TypeMark, "Type Mark"), new Choice(MarkSource.Mark, "Mark") };
        SideBox.ItemsSource = new[] { new Choice(true, "Interior"), new Choice(false, "Exterior") };
        TagBox.ItemsSource = Enum.GetValues<TagStyle>();
        SkippedExpander.Header = $"Skipped elements ({vm.Skipped.Count})";
        void CountWarnings() => WarningsExpander.Header = $"Warnings ({vm.Warnings.Count})";
        CountWarnings();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Warnings)) CountWarnings();
        };
        DataContext = vm;
    }

    private void Create(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CheckAll(object sender, RoutedEventArgs e) => _vm.CheckAll(true);

    private void CheckNone(object sender, RoutedEventArgs e) => _vm.CheckAll(false);

    private void AddField(object sender, RoutedEventArgs e)
    {
        if (AvailableList.SelectedItem is not FieldRow field) return;
        _vm.Add(field.Key);
        Select(field.Key);
    }

    private void RemoveField(object sender, RoutedEventArgs e)
    {
        if (SelectedList.SelectedItem is FieldRow field) _vm.Remove(field.Key);
    }

    private void MoveUp(object sender, RoutedEventArgs e) => Move(-1);

    private void MoveDown(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (SelectedList.SelectedItem is not FieldRow field) return;
        _vm.Move(field.Key, delta);
        Select(field.Key);
    }

    private void Select(string key) =>
        SelectedList.SelectedItem = SelectedList.Items.Cast<FieldRow>().FirstOrDefault(f => f.Key == key);

    private void FieldSelected(object sender, SelectionChangedEventArgs e)
    {
        var field = SelectedList.SelectedItem as FieldRow;
        _labelKey = field?.Key;
        LabelBox.Text = field?.Label ?? "";
        LabelBox.IsEnabled = field is not null;
    }

    private void CommitLabel(object sender, RoutedEventArgs e)
    {
        if (_labelKey is not { } key) return;
        var current = _vm.SelectedFields.FirstOrDefault(f => f.Key == key);
        if (current is null || current.Label == LabelBox.Text) return;
        var selected = (SelectedList.SelectedItem as FieldRow)?.Key ?? key;
        _vm.SetLabel(key, LabelBox.Text);
        Select(selected);
    }

    private void LabelKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitLabel(sender, e);
    }

    private void LoadSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = SettingsFilter };
        if (dialog.ShowDialog(this) != true) return;
        var (settings, warning) = SettingsStore.Load(dialog.FileName);
        // A file that cannot be read must not replace the current choices with the defaults.
        if (warning is null) _vm.Apply(settings);
        else Warn($"The settings were not loaded.\n\n{warning}");
    }

    private void SaveSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = SettingsFilter, FileName = "dwc-schedule-settings.json" };
        if (dialog.ShowDialog(this) != true) return;
        if (SettingsStore.TrySave(dialog.FileName, _vm.ToSettings()) is { } error) Warn(error);
    }

    private void Warn(string message) =>
        MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
}
