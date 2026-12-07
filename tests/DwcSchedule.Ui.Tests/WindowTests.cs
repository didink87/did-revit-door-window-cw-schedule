using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DwcSchedule.Core;
using DwcSchedule.Revit.Ui;

namespace DwcSchedule.Ui.Tests;

public class WindowTests
{
    private static void Sta(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The window did not close.");
        error?.Throw();
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Offscreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -4000;
        window.ShowActivated = false;
    }

    /// <summary>Saves the window's content to the folder named by DWC_PREVIEWS, when set.</summary>
    private static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("DWC_PREVIEWS") is not { Length: > 0 } folder) return;
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var margin = content.Margin;
        var size = new Size(content.ActualWidth + margin.Left + margin.Right, content.ActualHeight + margin.Top + margin.Bottom);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(SystemColors.WindowBrush, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null,
                new Rect(margin.Left, margin.Top, content.ActualWidth, content.ActualHeight));
        }
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(folder);
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }

    private static void Shown(Window window, Action check)
    {
        Offscreen(window);
        window.Show();
        Pump();
        try { check(); }
        finally { window.Close(); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    private static ScheduleViewModel Vm(ScheduleCategory category)
    {
        OpeningInstance Opening(long id, string type, string mark, double width) => new(id, type, category,
            "M_Door-Passage-Single-Flush", type, "", mark, width, 2100, 0, ["Lobby"],
            new Dictionary<string, string> { ["param:Unit"] = "A" }, null);
        return new ScheduleViewModel(category,
            [Opening(1001, "900 x 2100mm", "P1", 900), Opening(1002, "900 x 2100mm", "", 900),
                Opening(1003, "1050 x 2100mm", "P1", 1050)],
            [new SkippedElement(55, "Curtain Wall Dbl Glass: Door", SkipReason.CurtainPanelHosted)],
            ScheduleSettings.Default with { MarkSource = MarkSource.Mark });
    }

    [Theory]
    [InlineData(ScheduleCategory.Door)]
    [InlineData(ScheduleCategory.Window)]
    [InlineData(ScheduleCategory.CurtainWall)]
    public void Chooser_starts_on_the_last_category(ScheduleCategory last) => Sta(() =>
    {
        var window = new ChooserWindow(last);
        Shown(window, () =>
        {
            Assert.Equal(last, window.Category);
            Snapshot(window, "ui-chooser-" + last);
        });
    });

    [Fact]
    public void Chooser_confirms_a_chosen_category_with_Enter() => Sta(() =>
    {
        var window = new ChooserWindow(ScheduleCategory.Door);
        Offscreen(window);
        window.ContentRendered += (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            var curtain = (RadioButton)window.FindName("CurtainButton");
            curtain.IsChecked = true;
            curtain.Focus();
            InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(curtain)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            // Closes with a failing result if Enter did nothing.
            window.Dispatcher.BeginInvoke(window.Close, DispatcherPriority.ApplicationIdle);
        }, DispatcherPriority.ApplicationIdle);

        Assert.True(window.ShowDialog());
        Assert.Equal(ScheduleCategory.CurtainWall, window.Category);
    });

    [Fact]
    public void Schedule_window_shows_the_view_model() => Sta(() =>
    {
        var vm = Vm(ScheduleCategory.Door);
        var window = new ScheduleWindow(vm);
        Shown(window, () =>
        {
            Assert.Equal(vm.Items.Count, Descendants<DataGrid>(window).Single().Items.Count);
            var slots = Descendants<ComboBox>((ItemsControl)window.FindName("TitleSlots")).ToList();
            Assert.Equal(["TypeMark", "FamilyType", "Count"], slots.Select(c => (string?)c.SelectedValue));
            Snapshot(window, "ui-schedule-door");

            // Regrouping and loading replace the combo lists: the choices must survive.
            vm.MarkSource = MarkSource.TypeMark;
            vm.Apply(ScheduleSettings.Default with { Title = [new("Family", ""), new("", ""), new("Count", "")], Scale = 25 });
            Pump();
            Assert.Equal(["Family", "", "Count"], slots.Select(c => (string?)c.SelectedValue));
            Assert.Equal(["Family", "", "Count"], vm.Title.Select(t => t.Key));
            Assert.Contains(Descendants<ComboBox>(window), c => Equals(c.SelectedItem, 25));
        });
    });

    [Fact]
    public void Floor_plan_checkbox_visible_for_curtain_wall() => Sta(() =>
    {
        var window = new ScheduleWindow(Vm(ScheduleCategory.CurtainWall));
        // At its smallest size, to see that nothing is cut off.
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Shown(window, () =>
        {
            Assert.True(((CheckBox)window.FindName("FloorPlanBox")).IsVisible);
            Snapshot(window, "ui-schedule-curtain-min");
        });
    });

    [Fact]
    public void Assembly_views_checkbox_is_bound_and_explained() => Sta(() =>
    {
        var vm = Vm(ScheduleCategory.Door);
        var window = new ScheduleWindow(vm);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Shown(window, () =>
        {
            var box = Descendants<CheckBox>(window).Single(c => Equals(c.Content, "Section, 3D and sheet (uses assemblies)"));
            Assert.Equal("Puts one element of each type into a Revit assembly and makes a sheet per type. Remove them with Remove DID assemblies.",
                box.ToolTip);
            Assert.False(box.IsChecked);
            box.IsChecked = true;
            Assert.True(vm.AssemblyViews);
            Snapshot(window, "ui-schedule-door-min");
        });
    });

    [Fact]
    public void Progress_runs_the_work_and_closes() => Sta(() =>
    {
        var window = new ProgressWindow(3);
        Offscreen(window);

        var result = window.Run(step =>
        {
            Assert.True(step(0));
            Assert.True(step(1));
            Snapshot(window, "ui-progress");
            window.Close();
            Assert.True(window.IsVisible);
            Assert.False(step(2));
            Assert.False(step(3));
            Assert.Equal("Finishing...", ((TextBlock)window.FindName("Status")).Text);
            return 42;
        });

        Assert.Equal(42, result);
        Assert.False(window.IsVisible);
    });

    [Fact]
    public void Progress_passes_on_an_error_of_the_work() => Sta(() =>
    {
        var window = new ProgressWindow(1);
        Offscreen(window);

        Assert.Throws<InvalidOperationException>(() => window.Run<int>(_ => throw new InvalidOperationException("boom")));
    });

    [Fact]
    public void Summary_window_shows_the_text() => Sta(() =>
    {
        var text = RunSummary.Text(3, 1, 0, false, [("D-02", "Type is not in the project.")],
            [("W-01", "a schematic outline is shown.")], [new SkippedElement(55, "Fam: Door", SkipReason.ReadError)]);
        var window = new SummaryWindow(text);
        Shown(window, () => Snapshot(window, "ui-summary"));
    });
}
