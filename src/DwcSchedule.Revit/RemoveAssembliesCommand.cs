using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DwcSchedule.Core;
using DwcSchedule.Revit.Build;
using DwcSchedule.Revit.Ui;

namespace DwcSchedule.Revit;

[Transaction(TransactionMode.Manual)]
public sealed class RemoveAssembliesCommand : IExternalCommand
{
    private const string Caption = "Remove DID assemblies";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var doc = commandData.Application.ActiveUIDocument?.Document;
        if (doc is null || doc.IsFamilyDocument)
        {
            TaskDialog.Show(Caption, "Open a project first. This command does not work in the family editor.");
            return Result.Cancelled;
        }

        var (assemblies, views, sheets) = AssemblyRemover.Count(doc);
        if (assemblies + views + sheets == 0)
        {
            TaskDialog.Show(Caption, "This project has no assemblies, views or sheets made by the schedule.");
            return Result.Cancelled;
        }

        var confirm = new TaskDialog(Caption)
        {
            MainInstruction = "Remove the DID assemblies, their views and sheets?",
            MainContent = RunSummary.RemoveConfirm(assemblies, views, sheets),
            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            DefaultButton = TaskDialogResult.No
        };
        if (confirm.Show() != TaskDialogResult.Yes) return Result.Cancelled;

        var kept = new List<string>();
        (int Assemblies, int Views, int Sheets) removed;
        try
        {
            removed = AssemblyRemover.Remove(doc, kept);
        }
        catch (Exception e)
        {
            message = $"Nothing was removed. {(string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message)}";
            return Result.Failed;
        }

        var summary = new SummaryWindow(RunSummary.RemoveResult(removed.Assemblies, removed.Views, removed.Sheets, kept)) { Title = Caption };
        new WindowInteropHelper(summary).Owner = commandData.Application.MainWindowHandle;
        summary.ShowDialog();
        return Result.Succeeded;
    }
}
