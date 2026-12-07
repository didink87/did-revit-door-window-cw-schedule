using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DwcSchedule.Core;
using DwcSchedule.Revit.Build;
using DwcSchedule.Revit.Collect;
using DwcSchedule.Revit.Ui;

namespace DwcSchedule.Revit;

[Transaction(TransactionMode.Manual)]
public sealed class ScheduleCommand : IExternalCommand
{
    private const string Caption = "DID Schedule";
    private const string SeedFile = "DID_Seed_R2026.rvt";

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DID", "DwcSchedule", "settings.json");

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uidoc = commandData.Application.ActiveUIDocument;
        if (uidoc is null || uidoc.Document.IsFamilyDocument)
        {
            TaskDialog.Show(Caption, "Open a project first. This command does not work in the family editor.");
            return Result.Cancelled;
        }
        var doc = uidoc.Document;
        var owner = commandData.Application.MainWindowHandle;
        T Owned<T>(T window) where T : Window
        {
            new WindowInteropHelper(window).Owner = owner;
            return window;
        }

        var seedPath = Path.Combine(Path.GetDirectoryName(typeof(ScheduleCommand).Assembly.Location)!, SeedFile);
        if (!File.Exists(seedPath))
        {
            message = $"The legend seed file is missing: {seedPath}";
            return Result.Failed;
        }

        var (settings, warning) = SettingsStore.Load(SettingsPath);
        // An unreadable file is replaced by the next save, so it is copied aside first, or else left alone.
        var keepFile = false;
        if (warning is not null)
        {
            var backupError = SettingsStore.TryBackup(SettingsPath);
            keepFile = backupError is not null;
            TaskDialog.Show(Caption, warning + "\n\n" + (backupError is null
                ? $"A copy was saved to '{SettingsPath}.bak'."
                : $"{backupError} The file is left as it is, and your choices will not be saved."));
        }

        var chooser = Owned(new ChooserWindow(settings.LastCategory));
        if (chooser.ShowDialog() != true) return Result.Cancelled;
        var category = chooser.Category;

        var collected = category == ScheduleCategory.CurtainWall
            ? CurtainCollector.Collect(doc)
            : OpeningCollector.Collect(doc, category);
        if (collected.Instances.Count == 0)
        {
            var what = category == ScheduleCategory.CurtainWall ? "curtain walls" : $"{category.ToString().ToLowerInvariant()}s";
            var text = $"There are no {what} to schedule in this project.";
            if (collected.Skipped.Count > 0)
                text += $"\n\nSkipped elements ({collected.Skipped.Count})\n"
                        + string.Join("\n", collected.Skipped.Select(RunSummary.Line));
            Owned(new SummaryWindow(text)).ShowDialog();
            return Result.Cancelled;
        }

        var vm = new ScheduleViewModel(category, collected.Instances, collected.Skipped, settings);
        if (Owned(new ScheduleWindow(vm)).ShowDialog() != true) return Result.Cancelled;

        // The choices are kept for next time; failing to keep them must not stop the run.
        if (!keepFile && SettingsStore.TrySave(SettingsPath, vm.ToSettings()) is { } saveError)
            TaskDialog.Show(Caption, saveError);

        var items = vm.CheckedItems;
        var choose = ExistingPrompt(vm.AssemblyViews);
        BuildReport report;
        try
        {
            report = Owned(new ProgressWindow(items.Count)).Run(
                step => ScheduleBuilder.Build(doc, items, vm.BuildSettings(), seedPath, choose, step));
        }
        catch (Exception e)
        {
            // The builder's transaction group has rolled everything back.
            message = $"No legends were made. {(string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message)}";
            return Result.Failed;
        }

        Owned(new SummaryWindow(RunSummary.Text(report.Created, report.Updated, report.Kept, report.Cancelled,
            report.Failed, report.Warnings, collected.Skipped, report.ElementsAssembled, vm.AssemblyViews,
            report.SheetsCreated))).ShowDialog();
        if (report.Cancelled) return Result.Cancelled;
        // A run that built nothing was rolled back, which leaves no new view to show.
        if (report.LastView is { IsValidObject: true } view) uidoc.RequestViewChange(view);
        return Result.Succeeded;
    }

    /// <summary>Asks what to do with a legend that exists, until the user ticks "apply to all".</summary>
    private static Func<ScheduleItem, ExistingChoice> ExistingPrompt(bool assemblyViews)
    {
        ExistingChoice? always = null;
        return item =>
        {
            if (always is { } known) return known;
            var dialog = new TaskDialog(Caption)
            {
                MainInstruction = $"A legend for {item.Code} already exists.",
                MainContent = $"{item.FamilyName}: {item.TypeName}",
                CommonButtons = TaskDialogCommonButtons.Cancel,
                VerificationText = "Apply to all existing legends"
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Update",
                "Redraw what the schedule drew. Your own annotations and the place on sheets stay.");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Keep",
                assemblyViews
                    ? "Leave this legend as it is. No section or 3D view is made or refreshed for it; a missing sheet "
                      + "is still made from views that exist."
                    : "Leave this legend as it is.");
            var choice = dialog.Show() switch
            {
                TaskDialogResult.CommandLink1 => ExistingChoice.Update,
                TaskDialogResult.CommandLink2 => ExistingChoice.Keep,
                _ => ExistingChoice.Cancel
            };
            if (dialog.WasVerificationChecked()) always = choice;
            return choice;
        };
    }
}
