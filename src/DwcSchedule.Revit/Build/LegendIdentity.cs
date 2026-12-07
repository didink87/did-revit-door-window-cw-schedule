using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace DwcSchedule.Revit.Build;

/// <summary>
/// Marks the legends the add-in made and what it drew in them. A duplicated view inherits the mark, so it only
/// counts on the view whose UniqueId it names.
/// </summary>
public static class LegendIdentity
{
    private static readonly Guid SchemaId = new("7c1e5b52-3f0a-4d0e-9a57-2f6f0c9a4b11");
    private const string GroupKeyField = "GroupKey";
    private const string OwnerViewField = "OwnerView";
    private const string OwnedField = "Owned";

    public static void Write(View view, string groupKey, IReadOnlyList<ElementId> owned)
    {
        var doc = view.Document;
        Transactions.Run(doc, "Mark legend", () =>
        {
            var entity = new Entity(Schema());
            entity.Set(GroupKeyField, groupKey);
            entity.Set(OwnerViewField, view.UniqueId);
            entity.Set<IList<string>>(OwnedField, owned.Select(id => doc.GetElement(id).UniqueId).ToList());
            view.SetEntity(entity);
            return true;
        });
    }

    public static View? Find(Document doc, string groupKey) =>
        new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Where(v => v.ViewType == ViewType.Legend && !v.IsTemplate)
            .OrderBy(v => v.Id.Value)
            .FirstOrDefault(v => Own(v)?.Get<string>(GroupKeyField) == groupKey);

    /// <summary>The elements the add-in drew that are still in the view; empty for a view it did not make.</summary>
    public static IReadOnlyList<ElementId> Owned(View view) =>
        Own(view) is { } entity
            ? entity.Get<IList<string>>(OwnedField)
                .Select(view.Document.GetElement)
                .Where(e => e is not null && e.OwnerViewId == view.Id)
                .Select(e => e.Id)
                .ToList()
            : new List<ElementId>();

    private static Entity? Own(View view)
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId) is not { } schema) return null;
        var entity = view.GetEntity(schema);
        return entity.IsValid() && entity.Get<string>(OwnerViewField) == view.UniqueId ? entity : null;
    }

    private static Schema Schema()
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId) is { } existing) return existing;
        var builder = new SchemaBuilder(SchemaId);
        builder.SetSchemaName("DidDwcScheduleLegend");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.AddSimpleField(GroupKeyField, typeof(string));
        builder.AddSimpleField(OwnerViewField, typeof(string));
        builder.AddArrayField(OwnedField, typeof(string));
        return builder.Finish();
    }
}
