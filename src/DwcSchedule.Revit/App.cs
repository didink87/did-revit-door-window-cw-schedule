using Autodesk.Revit.UI;
using DwcSchedule.Revit.Ui;

namespace DwcSchedule.Revit;

public class App : IExternalApplication
{
    // Shared with the other DID add-ins: one "DID" tab. This add-in owns the "DID Schedule" panel.
    public const string TabName = "DID";
    public const string PanelName = "DID Schedule";

    public Result OnStartup(UIControlledApplication application)
    {
        try { application.CreateRibbonTab(TabName); }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { /* tab already created by another DID add-in */ }

        var panel = application.GetRibbonPanels(TabName).FirstOrDefault(p => p.Name == PanelName)
                    ?? application.CreateRibbonPanel(TabName, PanelName);
        panel.AddItem(new PushButtonData("DwcSchedule", "Door / Window / CW", typeof(App).Assembly.Location,
            typeof(ScheduleCommand).FullName)
        {
            ToolTip = "Create one legend view per door, window or curtain wall type.",
            Image = Icons.Get(16),
            LargeImage = Icons.Get(32),
        });
        panel.AddItem(new PushButtonData("DwcRemoveAssemblies", "Remove DID\nassemblies", typeof(App).Assembly.Location,
            typeof(RemoveAssembliesCommand).FullName)
        {
            ToolTip = "Remove the section and 3D views and the assemblies the schedule made. The elements stay.",
        });
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}
