using Autodesk.Revit.DB;
using DwcSchedule.Core;

namespace DwcSchedule.Revit.Build;

public enum ExistingChoice { Update, Keep, Cancel }

public record BuildReport(int Created, int Updated, int Kept, IReadOnlyList<(string Code, string Error)> Failed,
    bool Cancelled, View? LastView, IReadOnlyList<(string Code, string Message)> Warnings,
    int ElementsAssembled = 0, int SheetsCreated = 0);

/// <summary>Makes or refreshes one legend view per schedule item, as a single undo step.</summary>
public static class ScheduleBuilder
{
    // LEGEND_COMPONENT_VIEW values.
    private const int InteriorElevation = -6;
    private const int ExteriorElevation = -7;
    private const int FloorPlan = -8;

    private const double PlanWallExtraMm = 1000;
    // How far the drawn size may differ from the item's: casings make it larger, nothing should make it smaller.
    private const double OversizeMm = 150;
    private const double UndersizeMm = 10;
    private const double RoundingMm = 0.5;

    /// <param name="onExisting">Asked for every item that already has a legend.</param>
    /// <param name="shouldContinue">Called before each item and after the last one with the number of items done; false
    /// cancels the run.</param>
    public static BuildReport Build(Document doc, IReadOnlyList<ScheduleItem> items, ScheduleSettings s, string seedPath,
        Func<ScheduleItem, ExistingChoice> onExisting, Func<int, bool> shouldContinue)
    {
        var failed = new List<(string, string)>();
        var warnings = new List<(string, string)>();
        int created = 0, updated = 0, kept = 0, assembled = 0, sheets = 0;
        var sheetsChanged = false;
        View? last = null;
        BuildReport Cancelled() => new(0, 0, 0, failed, true, null, warnings);

        void Sheet(ScheduleItem item)
        {
            var sheet = SheetBuilder.Ensure(doc, item, s);
            if (sheet.Created) sheets++;
            sheetsChanged |= sheet.Changed;
            if (sheet.Warning is not null) warnings.Add((item.Code, sheet.Warning));
        }

        using var group = new TransactionGroup(doc, "DID Schedule");
        group.Start();
        var seed = SeedProvider.Import(doc, seedPath);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!shouldContinue(i))
            {
                group.RollBack();
                return Cancelled();
            }

            var existing = LegendIdentity.Find(doc, item.GroupKey);
            if (existing is not null)
            {
                var choice = onExisting(item);
                if (choice == ExistingChoice.Cancel)
                {
                    group.RollBack();
                    return Cancelled();
                }
                if (choice == ExistingChoice.Keep)
                {
                    kept++;
                    last = existing;
                    // From the views that are there already.
                    Sheet(item);
                    continue;
                }
            }

            try
            {
                var (view, warning) = Transactions.Run(doc, $"Legend {item.Code}",
                    () => BuildOne(doc, item, s, seed, existing));
                if (existing is null) created++;
                else updated++;
                last = view;
                if (warning is not null) warnings.Add((item.Code, warning));
            }
            catch (Exception e)
            {
                // Some Revit exceptions carry no message.
                failed.Add((item.Code, string.IsNullOrWhiteSpace(e.Message) ? e.GetType().Name : e.Message));
                continue;
            }

            // After the legend is in: what Revit refuses for the assembly costs only the views.
            var assembly = AssemblyViews.Ensure(doc, item, s);
            assembled += assembly.ElementsAssembled;
            if (assembly.Warning is not null) warnings.Add((item.Code, assembly.Warning));
            Sheet(item);
        }

        // A cancel asked for while the last item was built is only seen now.
        if (!shouldContinue(items.Count))
        {
            group.RollBack();
            return Cancelled();
        }

        // Nothing built: leave the project exactly as it was.
        if (created + updated == 0 && !sheetsChanged)
            group.RollBack();
        else
        {
            SeedProvider.Remove(doc, seed);
            group.Assimilate();
        }
        return new BuildReport(created, updated, kept, failed, false, last, warnings, assembled, sheets);
    }

    /// <summary>The real plan to draw for a curtain wall item; Failed when it was wanted and could not be read.</summary>
    internal static (CwPlan? Plan, bool Failed) PlanFor(Document doc, ScheduleItem item, ScheduleSettings s)
    {
        var wall = doc.GetElement(new ElementId(item.SampleElementId)) as Wall;
        // A straight wall shows its plan only on request.
        if (!s.FloorPlan && wall?.Location is LocationCurve { Curve: Line }) return (null, false);
        if (wall is null || item.Layout is not { } layout || CurtainPlanReader.Read(wall, layout) is not { } plan)
            return (null, true);
        if (!s.Interior) return (plan, false);

        // The interior elevation numbers the mirrored layout, whose panels keep their order.
        var mirrored = layout.Mirror(item.WidthMm);
        var seen = PanelNumbering.Number(mirrored);
        var labels = new Dictionary<string, string>();
        foreach (var (rect, label) in PanelNumbering.Number(layout))
        {
            var twin = mirrored.Panels[layout.Panels.TakeWhile(p => !ReferenceEquals(p, rect)).Count()];
            labels[label] = seen.First(p => ReferenceEquals(p.Rect, twin)).Label;
        }
        var turned = CurtainPlan.Rotate180(plan);
        return (turned with
        {
            Parts = turned.Parts.Select(p => p.Label is null ? p : p with { Label = labels[p.Label] }).ToList()
        }, false);
    }

    private static (View View, string? Warning) BuildOne(Document doc, ScheduleItem item, ScheduleSettings s,
        SeedViews seed, View? existing)
    {
        var curtain = item.Category == ScheduleCategory.CurtainWall;
        var template = !curtain && s.FloorPlan ? seed.ElevationPlan : seed.Elevation;
        var view = existing ?? (View)doc.GetElement(template.Duplicate(ViewDuplicateOption.WithDetailing));

        List<Element> components;
        if (existing is null)
            components = SeedProvider.Components(view);
        else
        {
            DeleteOwned(view);
            // The user's own legend components stay; only the ones copied now are used.
            components = curtain
                ? new List<Element>()
                : ElementTransformUtils.CopyElements(template, SeedProvider.Components(template).Select(c => c.Id).ToList(),
                    view, Transform.Identity, new CopyPasteOptions()).Select(doc.GetElement).ToList();
        }

        // Only a new view is named: the user may have renamed an existing one.
        if (existing is null) Name(view, item);
        view.Scale = s.Scale;

        var owned = new List<ElementId>();
        string? warning = null;
        Drawing drawing;
        if (curtain)
        {
            if (components.Count > 0) SafeDelete.Run(doc, components.Select(c => c.Id).ToList());
            var seen = s.Interior ? item with { Layout = item.Layout?.Mirror(item.WidthMm) } : item;
            var (realPlan, unread) = PlanFor(doc, item, s);
            if (unread)
                warning = "The real plan could not be read; "
                          + (item.Layout?.Arc is null ? "no plan is shown." : "the arc is shown.");
            var (primitives, content, plan) = CurtainElevation.Build(seen, s.Dimensions, s.Scale, realPlan);
            drawing = LegendComposer.Compose(seen, s, content, plan, primitives);
        }
        else
        {
            var (content, plan, schematic, measured, message) = PlaceComponents(doc, view, item, s, components, owned);
            warning = message;
            drawing = LegendComposer.Compose(item, s, content, plan, schematic, measured);
        }

        owned.AddRange(LegendRenderer.Render(view, drawing));
        LegendIdentity.Write(view, item.GroupKey, owned);
        return (view, warning);
    }

    /// <summary>
    /// Removes what the add-in drew before. Revit also deletes whatever hangs on it, such as a dimension the user
    /// placed on one of those lines, so the deletion is tried first and refused if it takes anything else visible.
    /// </summary>
    private static void DeleteOwned(View view)
    {
        var doc = view.Document;
        var owned = LegendIdentity.Owned(view).ToList();
        if (owned.Count == 0) return;

        ICollection<ElementId> removed;
        using (var trial = new SubTransaction(doc))
        {
            trial.Start();
            removed = SafeDelete.Run(doc, owned);
            trial.RollBack();
        }
        var lost = removed.Except(owned).Select(doc.GetElement)
            // Constraints and the like are Revit's own bookkeeping, not something the user placed.
            .Where(e => e is not null && e.OwnerViewId == view.Id && e.Category is { } category
                        && category.BuiltInCategory is not (BuiltInCategory.OST_Constraints or BuiltInCategory.OST_WeakDims))
            .Select(e => $"{e.Category.Name} (id {e.Id.Value})")
            .ToList();
        if (lost.Count > 0)
            throw new InvalidOperationException(
                $"Legend '{view.Name}' was not updated: it would also delete {string.Join(", ", lost)}, "
                + "attached to what the schedule drew. Remove or reattach these first.");
        SafeDelete.Run(doc, owned);
    }

    private static void Name(View view, ScheduleItem item)
    {
        var taken = new FilteredElementCollector(view.Document).OfClass(typeof(View)).Cast<View>()
            .Where(v => v.Id != view.Id)
            .Select(v => v.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        view.Name = ViewNaming.Name(item, taken);
    }

    /// <summary>
    /// Points the components at the type and moves them into place. A legend draws the type, so when that has neither
    /// the size of the item nor that of the sample's own shape (an instance-sized family) they are replaced by a
    /// schematic outline. Measured is set when only the shape matched, such as an arch above the opening.
    /// </summary>
    private static (Box Content, Box? Plan, IReadOnlyList<Primitive> Schematic, Box? Measured, string? Warning) PlaceComponents(
        Document doc, View view, ScheduleItem item, ScheduleSettings s, List<Element> components, List<ElementId> owned)
    {
        var symbol = doc.GetElement(item.TypeUid) as FamilySymbol
                     ?? throw new InvalidOperationException($"Type '{item.FamilyName}: {item.TypeName}' is not in the project.");
        var elevation = components.Single(c => Direction(c).AsInteger() != FloorPlan);
        var plan = components.SingleOrDefault(c => c.Id != elevation.Id);

        Retarget(elevation, symbol, s.Interior ? InteriorElevation : ExteriorElevation);
        if (plan is not null)
        {
            Retarget(plan, symbol, FloorPlan);
            plan.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH).Set(Feet(item.WidthMm + PlanWallExtraMm));
        }
        doc.Regenerate();

        var drawn = Visible(elevation, view);
        bool Matches(double width, double height) => drawn is not null
            && !Differs(drawn.MaxX - drawn.MinX, width) && !Differs(drawn.MaxY - drawn.MinY, height);
        var sized = Matches(item.WidthMm, item.HeightMm);
        if (!sized && !(drawn is not null && Shape(doc, view, item) is var (width, height) && Matches(width, height)))
        {
            SafeDelete.Run(doc, components.Select(c => c.Id).ToList());
            var size = drawn is null ? "nothing" : $"{drawn.MaxX - drawn.MinX:0} x {drawn.MaxY - drawn.MinY:0}";
            var (outline, box) = Schematic(item);
            return (box, null, outline, null,
                $"'{item.FamilyName}: {item.TypeName}' draws {size} in a legend instead of {item.WidthMm:0} x {item.HeightMm:0}; "
                + "a schematic outline is shown.");
        }

        // The host wall of the plan has to be longer than what is drawn in it.
        if (!sized)
            plan?.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH)
                .Set(Feet(drawn!.MaxX - drawn.MinX + PlanWallExtraMm));

        var (dx, dy) = LegendComposer.ElevationOffset(item, OpeningAnchor(doc, view, item, symbol, elevation));
        Move(elevation, dx, dy);
        owned.Add(elevation.Id);
        doc.Regenerate();
        var content = Visible(elevation, view)!;

        Box? planBox = null;
        if (plan is not null && Visible(plan, view) is { } before)
        {
            // Below the width dimension the composer puts one gap under the elevation.
            var gap = LegendDimensionGapMm * s.Scale;
            var top = Math.Min(content.MinY, 0) - (s.Dimensions ? 2 * gap : gap);
            var (planX, planY) = (-Mm(Drawn(plan, view).Transform.Origin.X), top - before.MaxY);
            Move(plan, planX, planY);
            planBox = new Box(before.MinX + planX, before.MinY + planY, before.MaxX + planX, before.MaxY + planY);
            owned.Add(plan.Id);
        }
        else if (plan is not null)
            SafeDelete.Run(doc, [plan.Id]);

        return (content, planBox, Array.Empty<Primitive>(), sized ? null : content, null);
    }

    /// <summary>Width and height in mm of the sample's solids, in its own axes; null without any.</summary>
    private static (double Width, double Height)? Shape(Document doc, View view, ScheduleItem item)
    {
        if (doc.GetElement(new ElementId(item.SampleElementId)) is not FamilyInstance sample) return null;
        var toLocal = sample.GetTransform().Inverse;
        var points = Points(sample.get_Geometry(new Options { DetailLevel = view.DetailLevel }), solidsOnly: true)
            .Select(toLocal.OfPoint).ToList();
        return points.Count == 0
            ? null
            : (Mm(points.Max(p => p.X) - points.Min(p => p.X)), Mm(points.Max(p => p.Z) - points.Min(p => p.Z)));
    }

    // LegendComposer's gap between the content and a dimension line, in paper millimetres.
    private const double LegendDimensionGapMm = 8;

    private static bool Differs(double drawn, double size) =>
        drawn - size > OversizeMm + RoundingMm || size - drawn > UndersizeMm + RoundingMm;

    private static (IReadOnlyList<Primitive> Primitives, Box Content) Schematic(ScheduleItem item)
    {
        var (x, bottom, top) = (item.WidthMm / 2, item.SillMm, item.SillMm + item.HeightMm);
        Pt a = new(-x, bottom), b = new(x, bottom), c = new(x, top), d = new(-x, top);
        var lines = new List<Primitive>
        {
            new LinePrim(a, b, LineKind.Outline), new LinePrim(b, c, LineKind.Outline),
            new LinePrim(c, d, LineKind.Outline), new LinePrim(d, a, LineKind.Outline)
        };
        if (item.Category == ScheduleCategory.Door)
        {
            var middle = new Pt(-x, (bottom + top) / 2);
            lines.Add(new LinePrim(c, middle, LineKind.Swing));
            lines.Add(new LinePrim(b, middle, LineKind.Swing));
        }
        return (lines, new Box(-x, bottom, x, top));
    }

    /// <summary>Where the middle of the opening's bottom edge is drawn.</summary>
    private static Pt OpeningAnchor(Document doc, View view, ScheduleItem item, FamilySymbol symbol, Element component)
    {
        var sample = doc.GetElement(new ElementId(item.SampleElementId)) as FamilyInstance
                     ?? throw new InvalidOperationException($"Element {item.SampleElementId} is no longer in the project.");
        var level = doc.GetElement(sample.LevelId) as Level
                    ?? throw new InvalidOperationException($"Element {item.SampleElementId} has no level.");
        var sill = sample.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.AsDouble() ?? 0;
        var openingBottom = sill - (sample.GetTransform().Origin.Z - level.Elevation);
        var floor = component.get_BoundingBox(view).Min.Y - symbol.get_BoundingBox(null).Min.Z;
        return new Pt(Mm(Drawn(component, view).Transform.Origin.X), Mm(floor + openingBottom));
    }

    private static Parameter Direction(Element component) => component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_VIEW);

    private static void Retarget(Element component, FamilySymbol symbol, int direction)
    {
        component.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).Set(symbol.Id);
        Direction(component).Set(direction);
    }

    private static void Move(Element element, double dxMm, double dyMm)
    {
        var move = new XYZ(Feet(dxMm), Feet(dyMm), 0);
        if (!move.IsZeroLength()) ElementTransformUtils.MoveElement(element.Document, element.Id, move);
    }

    private static GeometryInstance Drawn(Element component, View view) =>
        component.get_Geometry(new Options { View = view }).OfType<GeometryInstance>().First();

    /// <summary>What the component shows, in mm. Its bounding box can hold invisible geometry.</summary>
    private static Box? Visible(Element component, View view)
    {
        var points = Points(component.get_Geometry(new Options { View = view })).ToList();
        return points.Count == 0
            ? null
            : new Box(Mm(points.Min(p => p.X)), Mm(points.Min(p => p.Y)), Mm(points.Max(p => p.X)), Mm(points.Max(p => p.Y)));
    }

    private static IEnumerable<XYZ> Points(GeometryElement? geometry, bool solidsOnly = false) =>
        geometry is null
            ? Enumerable.Empty<XYZ>()
            : geometry.SelectMany(item => item switch
            {
                GeometryInstance instance => Points(instance.GetInstanceGeometry(), solidsOnly),
                Solid solid => solid.Edges.Cast<Edge>().SelectMany(e => e.Tessellate()),
                Curve { IsBound: true } curve when !solidsOnly => curve.Tessellate(),
                Mesh mesh when !solidsOnly => mesh.Vertices,
                _ => Enumerable.Empty<XYZ>()
            });

    private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);

    private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
}
