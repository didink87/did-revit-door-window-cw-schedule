using Autodesk.Revit.DB;
using DwcSchedule.Core;

namespace DwcSchedule.Revit.Collect;

/// <summary>
/// Reads the curtain walls of a model. Never writes to it. Each layout is seen from the exterior and developed along
/// the wall's location curve: U is the length from the viewer's left, V the height, both in mm and starting at 0.
/// </summary>
public static class CurtainCollector
{
    private const double SimplifyToleranceMm = 1;
    private const int CurveSegments = 720;

    private sealed record Part(List<(double U, double V)> Points, string TypeName, CwKind Kind);

    public static CollectResult Collect(Document doc)
    {
        var walls = new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>()
            .Where(w => w.WallType.Kind == WallKind.Curtain).OrderBy(w => w.Id.Value).ToList();
        // A curtain wall used as a panel of another one is part of that wall, not a wall of the schedule.
        var nested = walls.Where(w => w.CurtainGrid is not null)
            .SelectMany(w => w.CurtainGrid.GetPanelIds())
            .Select(id => doc.GetElement(id)).OfType<Panel>()
            .Select(p => p.FindHostPanel())
            .ToHashSet();

        var instances = new List<OpeningInstance>();
        var skipped = new List<SkippedElement>();
        foreach (var wall in walls)
        {
            try
            {
                var type = wall.WallType;
                void Skip(SkipReason reason) =>
                    skipped.Add(new SkippedElement(wall.Id.Value, $"{type.FamilyName}: {type.Name}", reason));

                if (wall.DemolishedPhaseId != ElementId.InvalidElementId) Skip(SkipReason.Demolished);
                else if (wall.DesignOption is { IsPrimary: false }) Skip(SkipReason.SecondaryOption);
                else if (nested.Contains(wall.Id)) Skip(SkipReason.CurtainPanelHosted);
                else if (Layout(wall) is not { } layout) Skip(SkipReason.NoGeometry);
                else
                    instances.Add(new OpeningInstance(
                        wall.Id.Value,
                        type.UniqueId,
                        ScheduleCategory.CurtainWall,
                        type.FamilyName,
                        type.Name,
                        OpeningCollector.Text(type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)),
                        OpeningCollector.Text(wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)),
                        layout.Panels.Concat(layout.Mullions).Max(r => r.U1),
                        layout.Panels.Concat(layout.Mullions).Max(r => r.V1),
                        Mm(wall.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET)?.AsDouble() ?? 0),
                        new List<string>(),
                        OpeningCollector.Fields(wall, type),
                        layout));
            }
            // One unreadable wall must not lose the others.
            catch (Exception e)
            {
                skipped.Add(new SkippedElement(wall.Id.Value, $"{wall.Name} ({e.Message})",
                    SkipReason.ReadError));
            }
        }
        return new CollectResult(instances, skipped);
    }

    /// <summary>Null when the wall has no grid cell with an outline.</summary>
    private static CurtainLayout? Layout(Wall wall)
    {
        if (wall.CurtainGrid is not { } grid || wall.Location is not LocationCurve { Curve: var curve }) return null;
        var doc = wall.Document;
        var toLayout = Developer(curve, wall.Flipped);

        var panels = Panels(doc, grid, toLayout).ToList();
        if (panels.Count == 0) return null;

        var mullions = new List<Part>();
        foreach (var mullion in grid.GetMullionIds().Select(doc.GetElement))
        {
            var points = Solids(mullion.get_Geometry(new Options()))
                .SelectMany(s => s.Edges.Cast<Edge>())
                .SelectMany(e => e.Tessellate())
                .Select(MullionMap(curve, mullion, toLayout))
                .ToList();
            if (points.Count > 0) mullions.Add(new Part(ConvexHull(points), TypeName(mullion), CwKind.Mullion));
        }

        var all = panels.Concat(mullions).SelectMany(p => p.Points).ToList();
        var (minU, minV) = (all.Min(p => p.U), all.Min(p => p.V));
        CwRect Rect(Part part) => ToRect(part with
        {
            Points = part.Points.Select(p => (Round(p.U - minU), Round(p.V - minV))).ToList()
        });
        return new CurtainLayout(panels.Select(Rect).ToList(), mullions.Select(Rect).ToList(), PlanArc(curve, wall.Flipped));
    }

    /// <summary>
    /// One part per outer loop of every grid cell, whatever fills it (empty panels and wall panels have no usable
    /// geometry). A hole inside a cell cannot be expressed by <see cref="CwRect"/> and is not drawn.
    /// </summary>
    private static IEnumerable<Part> Panels(Document doc, CurtainGrid grid, Func<XYZ, (double U, double V)> toLayout)
    {
        var us = grid.GetUGridLineIds().Append(ElementId.InvalidElementId).ToList();
        var vs = grid.GetVGridLineIds().Append(ElementId.InvalidElementId).ToList();
        var seen = new HashSet<ElementId>();
        foreach (var u in us)
        foreach (var v in vs)
        {
            ElementId id;
            List<List<(double U, double V)>> loops;
            try
            {
                loops = grid.GetCell(u, v).CurveLoops.Cast<CurveArray>()
                    .Select(loop => Simplify(loop.Cast<Curve>()
                        // Without the last point of each curve: it is the first one of the next.
                        .SelectMany(c => c.Tessellate().SkipLast(1))
                        .Select(toLayout).ToList()))
                    .Where(loop => loop.Count >= 3)
                    .ToList();
                id = grid.GetPanel(u, v).Id;
            }
            // There is no cell here: it was merged into a neighbour, or lies outside an edited profile.
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { continue; }
            if (loops.Count == 0 || !seen.Add(id)) continue;

            var (typeName, kind) = Content(doc.GetElement(id));
            foreach (var loop in loops.Where(l => !loops.Any(other => other != l && Inside(l, other))))
                yield return new Part(loop, typeName, kind);
        }
    }

    private static (string TypeName, CwKind Kind) Content(Element panel)
    {
        // A wall used as a panel leaves a placeholder panel in the grid which points to the wall.
        if (panel is Panel placeholder && panel.Document.GetElement(placeholder.FindHostPanel()) is Wall host)
            return (TypeName(host), CwKind.WallPanel);
        var kind = panel switch
        {
            Wall => CwKind.WallPanel,
            { Category.BuiltInCategory: BuiltInCategory.OST_Doors } => CwKind.Door,
            { Category.BuiltInCategory: BuiltInCategory.OST_Windows } => CwKind.Window,
            _ => Solids(panel.get_Geometry(new Options())).Any() ? CwKind.Panel : CwKind.EmptyPanel
        };
        return (TypeName(panel), kind);
    }

    private static string TypeName(Element element) => element.Document.GetElement(element.GetTypeId()) is ElementType type
        ? $"{type.FamilyName}: {type.Name}"
        : element.Name;

    internal static IEnumerable<Solid> Solids(GeometryElement? geometry) =>
        geometry is null
            ? Enumerable.Empty<Solid>()
            : geometry.SelectMany(item => item switch
            {
                GeometryInstance instance => Solids(instance.GetInstanceGeometry()),
                Solid { Volume: > 1e-9 } solid => new[] { solid },
                _ => Enumerable.Empty<Solid>()
            });

    /// <summary>
    /// Maps a model point to (length along the curve from the viewer's left, height), in mm. The viewer stands outside:
    /// the exterior is left of the curve's direction, right of it when the wall is flipped. (Wall.Orientation does not
    /// follow Flip on curtain walls, so it is not used.) Points past the ends are extended along the end tangents.
    /// </summary>
    internal static Func<XYZ, (double U, double V)> Developer(Curve curve, bool flipped)
    {
        var segments = curve is Line ? 1 : CurveSegments;
        var points = Enumerable.Range(0, segments + 1).Select(i => curve.Evaluate((double)i / segments, true)).ToList();
        var starts = new double[segments + 1];
        for (var i = 0; i < segments; i++)
            starts[i + 1] = starts[i] + Math.Sqrt(Square(points[i + 1].X - points[i].X) + Square(points[i + 1].Y - points[i].Y));
        var length = starts[segments];

        return point =>
        {
            var best = double.MaxValue;
            var along = 0.0;
            for (var i = 0; i < segments; i++)
            {
                var size = starts[i + 1] - starts[i];
                var (dx, dy) = ((points[i + 1].X - points[i].X) / size, (points[i + 1].Y - points[i].Y) / size);
                var (px, py) = (point.X - points[i].X, point.Y - points[i].Y);
                var t = px * dx + py * dy;
                if (i > 0) t = Math.Max(t, 0);
                if (i < segments - 1) t = Math.Min(t, size);
                var distance = Square(px - t * dx) + Square(py - t * dy);
                if (distance >= best) continue;
                best = distance;
                along = starts[i] + t;
            }
            return (Mm(flipped ? along : length - along), Mm(point.Z));
        };
    }

    /// <summary>
    /// On a curved wall a straight (vertical) mullion faces the way of a flat panel, not along the radius, so developing
    /// each point would distort its width. Its axis is developed instead, and widths are measured across its face.
    /// </summary>
    private static Func<XYZ, (double U, double V)> MullionMap(Curve wall, Element element,
        Func<XYZ, (double U, double V)> toLayout)
    {
        if (wall is Line || element is not Mullion { LocationCurve: Line axis } mullion) return toLayout;
        var origin = axis.GetEndPoint(0);
        var across = XYZ.BasisZ.CrossProduct(mullion.FacingOrientation).Normalize();
        var u = toLayout(origin).U;
        if (toLayout(origin + across).U < u) across = -across;
        return point => (u + Mm((point - origin).DotProduct(across)), Mm(point.Z));
    }

    private static CwArc? PlanArc(Curve curve, bool flipped)
    {
        if (curve is not Arc arc) return null;
        var exterior = XYZ.BasisZ.CrossProduct(arc.ComputeDerivatives(0.5, true).BasisX) * (flipped ? -1 : 1);
        var concave = (arc.Center - arc.Evaluate(0.5, true)).DotProduct(exterior) > 0;
        return new CwArc(Mm(arc.Radius), arc.Length / arc.Radius * 180 / Math.PI, concave);
    }

    private static CwRect ToRect(Part part)
    {
        var points = part.Points;
        var (u0, u1) = (points.Min(p => p.U), points.Max(p => p.U));
        var (v0, v1) = (points.Min(p => p.V), points.Max(p => p.V));
        bool Near(double a, double b) => Math.Abs(a - b) <= SimplifyToleranceMm;
        var rectangle = points.Count == 4 && points.All(p => (Near(p.U, u0) || Near(p.U, u1)) && (Near(p.V, v0) || Near(p.V, v1)));
        return new CwRect(u0, v0, u1, v1, part.TypeName, part.Kind, rectangle ? null : points);
    }

    /// <summary>Drops repeated points and points on the line between their neighbours.</summary>
    internal static List<(double U, double V)> Simplify(List<(double U, double V)> polygon)
    {
        var result = polygon.ToList();
        for (var i = 0; result.Count > 2 && i < result.Count;)
        {
            var a = result[(i + result.Count - 1) % result.Count];
            var p = result[i];
            var b = result[(i + 1) % result.Count];
            var span = Math.Sqrt(Square(b.U - a.U) + Square(b.V - a.V));
            var distance = Math.Sqrt(Square(p.U - a.U) + Square(p.V - a.V));
            var off = span > 0 ? Math.Abs((b.U - a.U) * (p.V - a.V) - (b.V - a.V) * (p.U - a.U)) / span : distance;
            if (distance > SimplifyToleranceMm && off > SimplifyToleranceMm)
            {
                i++;
                continue;
            }
            result.RemoveAt(i);
            i = Math.Max(i - 1, 0);
        }
        return result;
    }

    internal static List<(double U, double V)> ConvexHull(List<(double U, double V)> points)
    {
        var sorted = points.OrderBy(p => p.U).ThenBy(p => p.V).ToList();
        var hull = new List<(double U, double V)>();
        // Lower chain left to right, then upper chain back.
        foreach (var chain in new[] { sorted, Enumerable.Reverse(sorted).ToList() })
        {
            var start = hull.Count;
            foreach (var p in chain)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return Simplify(hull);

        static double Cross((double U, double V) o, (double U, double V) a, (double U, double V) b) =>
            (a.U - o.U) * (b.V - o.V) - (a.V - o.V) * (b.U - o.U);
    }

    /// <summary>Whether a loop lies inside another one (loops of a cell do not cross), by ray casting from an edge midpoint.</summary>
    private static bool Inside(List<(double U, double V)> loop, List<(double U, double V)> other)
    {
        var (u, v) = ((loop[0].U + loop[1].U) / 2, (loop[0].V + loop[1].V) / 2);
        var inside = false;
        for (var i = 0; i < other.Count; i++)
        {
            var (a, b) = (other[i], other[(i + 1) % other.Count]);
            if (a.V > v != b.V > v && u < a.U + (v - a.V) / (b.V - a.V) * (b.U - a.U)) inside = !inside;
        }
        return inside;
    }

    private static double Square(double value) => value * value;

    /// <summary>To 0.1 mm, so that floating noise does not tell equal walls apart.</summary>
    private static double Round(double value) => Math.Round(value, 1);

    private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
}
