using Autodesk.Revit.DB;

namespace DwcSchedule.Revit.Build;

/// <summary>The two template legends: an elevation component, and an elevation plus a floor plan component.</summary>
public record SeedViews(View Elevation, View ElevationPlan);

/// <summary>
/// Legend components cannot be created through the API, so they are copied from a seed file.
/// </summary>
public static class SeedProvider
{
    public static SeedViews Import(Document doc, string seedPath)
    {
        var seed = doc.Application.OpenDocumentFile(seedPath);
        try
        {
            var legends = new FilteredElementCollector(seed).OfClass(typeof(View)).Cast<View>()
                .Where(v => v.ViewType == ViewType.Legend && !v.IsTemplate).Select(v => v.Id).ToList();
            return Transactions.Run(doc, "Import legend seed", () => Copy(seed, legends, doc));
        }
        finally { seed.Close(false); }
    }

    public static void Remove(Document doc, SeedViews seed) => Transactions.Run(doc, "Remove legend seed", () =>
        SafeDelete.Run(doc, [seed.Elevation.Id, seed.ElevationPlan.Id]));

    private static SeedViews Copy(Document seed, ICollection<ElementId> legends, Document doc)
    {
        var before = Everything(doc).Select(e => e.Id).ToHashSet();
        var options = new CopyPasteOptions();
        options.SetDuplicateTypeNamesHandler(new UseDestinationTypes());
        var views = ElementTransformUtils.CopyElements(seed, legends, doc, Transform.Identity, options)
            .Select(doc.GetElement).OfType<View>()
            // Told apart by content: the project may already use the seed names.
            .OrderBy(v => Components(v).Count).ToList();
        if (views.Count != 2 || Components(views[0]).Count != 1 || Components(views[1]).Count != 2)
            throw new InvalidOperationException("The legend seed file does not hold the two expected legends.");

        // The copy drags in a view title family and a material asset which nothing uses.
        var junk = Everything(doc).Where(e => !before.Contains(e.Id))
            .Where(e => e is Family or PropertySetElement
                        || (e.Category?.BuiltInCategory == BuiltInCategory.OST_LegendComponents
                            && e.OwnerViewId == ElementId.InvalidElementId))
            .Select(e => e.Id).ToList();
        if (junk.Count > 0)
            SafeDelete.Run(doc, junk);
        return new SeedViews(views[0], views[1]);
    }

    internal static List<Element> Components(View view) => new FilteredElementCollector(view.Document, view.Id)
        .OfCategory(BuiltInCategory.OST_LegendComponents).ToList();

    private static IEnumerable<Element> Everything(Document doc) => new FilteredElementCollector(doc)
        .WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true)));

    private sealed class UseDestinationTypes : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) =>
            DuplicateTypeAction.UseDestinationTypes;
    }
}
