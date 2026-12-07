using Autodesk.Revit.DB;

namespace DwcSchedule.Revit.Build;

/// <summary>
/// The only way the add-in deletes. Deleting an assembly (or its type) also deletes its members, which are the user's
/// doors and panels, so that is refused.
/// </summary>
public static class SafeDelete
{
    public static ICollection<ElementId> Run(Document doc, ICollection<ElementId> ids)
    {
        if (ids.Any(id => doc.GetElement(id) is AssemblyInstance or AssemblyType))
            throw new InvalidOperationException("Refused: deleting an assembly would delete the elements in it.");
        return doc.Delete(ids);
    }
}
