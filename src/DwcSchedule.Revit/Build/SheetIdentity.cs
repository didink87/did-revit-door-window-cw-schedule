using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace DwcSchedule.Revit.Build;

/// <summary>
/// Marks the sheets the add-in made and what it put on them. A duplicated sheet inherits the mark, so it only counts on
/// the sheet whose UniqueId it names.
/// </summary>
public static class SheetIdentity
{
    private static readonly Guid SchemaId = new("2d8f4a17-9c63-4b0e-a5d2-71e8b3f6c940");
    private const string GroupKeyField = "GroupKey";
    private const string OwnerField = "OwnerUid";
    private const string PlacedField = "Placed";

    /// <param name="placed">UniqueIds of the title block and viewports the add-in put on the sheet.</param>
    public static void Write(ViewSheet sheet, string groupKey, IEnumerable<string> placed)
    {
        var entity = new Entity(Schema());
        entity.Set(GroupKeyField, groupKey);
        entity.Set(OwnerField, sheet.UniqueId);
        entity.Set<IList<string>>(PlacedField, placed.Distinct().ToList());
        sheet.SetEntity(entity);
    }

    /// <summary>The sheets the add-in made.</summary>
    public static List<ViewSheet> All(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(ViewSheet))
        .Cast<ViewSheet>().Where(s => Own(s) is not null).OrderBy(s => s.Id.Value).ToList();

    public static ViewSheet? Find(Document doc, string groupKey) =>
        All(doc).FirstOrDefault(s => Own(s)!.Get<string>(GroupKeyField) == groupKey);

    public static IList<string> Placed(ViewSheet sheet) =>
        Own(sheet)?.Get<IList<string>>(PlacedField) ?? new List<string>();

    private static Entity? Own(ViewSheet sheet)
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId) is not { } schema) return null;
        var entity = sheet.GetEntity(schema);
        return entity.IsValid() && entity.Get<string>(OwnerField) == sheet.UniqueId ? entity : null;
    }

    private static Schema Schema()
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId) is { } existing) return existing;
        var builder = new SchemaBuilder(SchemaId);
        builder.SetSchemaName("DidDwcScheduleSheet");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.AddSimpleField(GroupKeyField, typeof(string));
        builder.AddSimpleField(OwnerField, typeof(string));
        builder.AddArrayField(PlacedField, typeof(string));
        return builder.Finish();
    }
}
