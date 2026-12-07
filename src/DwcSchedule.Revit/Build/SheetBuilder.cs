using Autodesk.Revit.DB;
using DwcSchedule.Core;

namespace DwcSchedule.Revit.Build;

public record SheetResult(bool Created, bool Changed, string? Warning);

/// <summary>
/// Gives a schedule item its own sheet with the legend, section and 3D view. Only sheets the add-in marked are ever
/// changed, and a viewport that is there is never moved.
/// </summary>
public static class SheetBuilder
{
    // Paper millimetres. The gap leaves room for the viewport's title.
    // A title block's border is some 20 mm in from the paper edge.
    private const double MarginMm = 25;
    private const double GapMm = 20;

    /// <summary>Never throws for what Revit does not allow: the sheet work is rolled back and returned as a warning.</summary>
    public static SheetResult Ensure(Document doc, ScheduleItem item, ScheduleSettings s)
    {
        var none = new SheetResult(false, false, null);
        if (!s.AssemblyViews) return none;
        try
        {
            // Without section and 3D views there is nothing the sheet is for.
            var views = AssemblyViews.ViewsOf(doc, item);
            if (views.Count == 0) return none;
            if (LegendIdentity.Find(doc, item.GroupKey) is { } legend) views.Insert(0, legend);

            using var group = new TransactionGroup(doc, $"Sheet {item.Code}");
            group.Start();
            var result = Transactions.Run(doc, "Sheet", () => Make(doc, item, views));
            if (result.Changed) group.Assimilate();
            else group.RollBack();
            return result;
        }
        catch (Exception e)
        {
            var reason = string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message;
            return new SheetResult(false, false, $"No sheet: {reason}");
        }
    }

    private static SheetResult Make(Document doc, ScheduleItem item, List<View> views)
    {
        var sheet = SheetIdentity.Find(doc, item.GroupKey);
        var created = sheet is null;
        sheet ??= Create(doc, item);

        var shown = Viewports(sheet).Select(p => p.ViewId).ToHashSet();
        var added = new List<Viewport>();
        var refused = new List<string>();
        foreach (var view in views.Where(v => !shown.Contains(v.Id)))
        {
            if (Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
            {
                var viewport = Viewport.Create(doc, sheet.Id, view.Id, XYZ.Zero);
                if (view.ViewType == ViewType.Legend) HideTitle(viewport);
                added.Add(viewport);
            }
            else
                refused.Add($"'{view.Name}' {Where(doc, view)}");
        }

        var warnings = new List<string>();
        if (refused.Count > 0)
            warnings.Add($"Not put on sheet {sheet.SheetNumber}: {string.Join("; ", refused)}.");
        if (added.Count > 0 && !Arrange(sheet, added))
            warnings.Add($"The views do not fit the title block of sheet {sheet.SheetNumber}; use a larger title block "
                         + "or a smaller drawing.");

        var changed = created || added.Count > 0;
        if (changed)
        {
            var placed = SheetIdentity.Placed(sheet).Concat(added.Select(p => p.UniqueId));
            if (created) placed = placed.Concat(TitleBlocks(sheet).Select(t => t.UniqueId));
            SheetIdentity.Write(sheet, item.GroupKey, placed);
        }
        return new SheetResult(created, changed, warnings.Count == 0 ? null : string.Join(" ", warnings));
    }

    private static ViewSheet Create(Document doc, ScheduleItem item)
    {
        var titleBlock = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
            .WhereElementIsElementType().ToElementIds().OrderBy(id => id.Value).FirstOrDefault() ?? ElementId.InvalidElementId;
        var taken = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
            .Select(v => v.SheetNumber).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sheet = ViewSheet.Create(doc, titleBlock);
        var number = AssemblyViews.BaseName(item);
        sheet.SheetNumber = AssemblyViews.Unused(number, taken);
        var category = item.Category == ScheduleCategory.CurtainWall ? "Curtain Wall" : item.Category.ToString();
        sheet.Name = $"{category} {number["DID-".Length..]}";
        doc.Regenerate();
        return sheet;
    }

    /// <summary>Gives our viewport a type of the project without a title, if there is one.</summary>
    private static void HideTitle(Viewport viewport)
    {
        var untitled = viewport.GetValidTypes().OrderBy(id => id.Value).FirstOrDefault(id =>
            viewport.Document.GetElement(id).get_Parameter(BuiltInParameter.VIEWPORT_ATTR_SHOW_LABEL)?.AsInteger() == 0);
        if (untitled is not null) viewport.ChangeTypeId(untitled);
    }

    internal static List<Viewport> Viewports(ViewSheet sheet) =>
        sheet.GetAllViewports().Select(id => (Viewport)sheet.Document.GetElement(id)).ToList();

    private static IEnumerable<Element> TitleBlocks(ViewSheet sheet) =>
        new FilteredElementCollector(sheet.Document, sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks);

    private static string Where(Document doc, View view) =>
        new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
            .FirstOrDefault(p => p.ViewId == view.Id) is { } viewport
            ? $"is already on sheet {((ViewSheet)doc.GetElement(viewport.SheetId)).SheetNumber}"
            : "cannot be placed";

    /// <summary>
    /// Places the new viewports, the legend first and the others stacked beside it, right of what is on the sheet.
    /// False when they do not fit the title block.
    /// </summary>
    private static bool Arrange(ViewSheet sheet, List<Viewport> added)
    {
        var doc = sheet.Document;
        doc.Regenerate();
        var margin = Feet(MarginMm);
        var gap = Feet(GapMm);
        var frame = TitleBlocks(sheet).FirstOrDefault()?.get_BoundingBox(sheet);
        var old = Viewports(sheet).Where(p => added.All(a => a.Id != p.Id)).Select(p => p.GetBoxOutline()).ToList();

        var left = old.Count > 0 ? old.Max(o => o.MaximumPoint.X) + gap : (frame?.Min.X ?? 0) + margin;
        var top = old.Count > 0 ? old.Max(o => o.MaximumPoint.Y) : (frame?.Max.Y ?? 0) - margin;
        var sizes = added.ToDictionary(p => p.Id, p =>
        {
            var box = p.GetBoxOutline();
            return box.MaximumPoint - box.MinimumPoint;
        });

        void Put(Viewport viewport, double x, double y)
        {
            var size = sizes[viewport.Id];
            viewport.SetBoxCenter(new XYZ(x + size.X / 2, y - size.Y / 2, 0));
        }

        var rest = added.ToList();
        if (rest.FirstOrDefault(p => ((View)doc.GetElement(p.ViewId)).ViewType == ViewType.Legend) is { } legend)
        {
            Put(legend, left, top);
            left += sizes[legend.Id].X + gap;
            rest.Remove(legend);
        }
        var height = rest.Sum(p => sizes[p.Id].Y) + gap * (rest.Count - 1);
        var stack = frame is null || height <= top - frame.Min.Y - margin;
        foreach (var viewport in rest)
        {
            Put(viewport, left, top);
            if (stack) top -= sizes[viewport.Id].Y + gap;
            else left += sizes[viewport.Id].X + gap;
        }

        if (frame is null) return true;
        doc.Regenerate();
        return added.Select(p => p.GetBoxOutline()).All(o =>
            o.MinimumPoint.X >= frame.Min.X && o.MaximumPoint.X <= frame.Max.X
            && o.MinimumPoint.Y >= frame.Min.Y && o.MaximumPoint.Y <= frame.Max.Y);
    }

    private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
}
