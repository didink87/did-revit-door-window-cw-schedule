using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace DwcSchedule.Revit.Ui;

/// <summary>
/// Runs work on the calling thread (the Revit API allows no other) while this dialog is modal. The work calls back
/// before each step and after the last; that is when the window repaints and a click on Cancel is seen.
/// </summary>
public partial class ProgressWindow : Window
{
    private readonly int _total;
    private bool _cancelled;
    private bool _finished;

    public ProgressWindow(int total)
    {
        InitializeComponent();
        _total = total;
        Bar.Maximum = total;
    }

    /// <summary>Shows the window, runs the work and closes. Exceptions of the work reach the caller.</summary>
    public T Run<T>(Func<Func<int, bool>, T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        ContentRendered += (_, _) =>
        {
            try { result = work(Step); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            _finished = true;
            Close();
        };
        ShowDialog();
        error?.Throw();
        return result;
    }

    /// <returns>False once the user has asked to cancel.</returns>
    private bool Step(int done)
    {
        Bar.Value = done;
        Status.Text = done < _total ? $"Legend {done + 1} of {_total}..." : "Finishing...";
        // Lets pending painting and input run before the next, blocking, step.
        Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        return !_cancelled;
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        _cancelled = true;
        CancelButton.IsEnabled = false;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window while the work runs only asks it to stop.
        if (!_finished)
        {
            e.Cancel = true;
            _cancelled = true;
        }
        base.OnClosing(e);
    }
}
