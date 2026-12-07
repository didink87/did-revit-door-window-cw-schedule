using Autodesk.Revit.DB;
using DwcSchedule.Core;
using DwcSchedule.Revit.Collect;

namespace DwcSchedule.Revit.Build;

/// <summary>
/// Cuts a curtain wall horizontally through the middle of its lowest panel row. Never writes to the model.
/// </summary>
public static class CurtainPlanReader
{
    private const double RowToleranceMm = 5;
    private const double FaceTolerance = 1e-4;

    /// <param name="layout">The wall's layout as collected (seen from the exterior), which gives the panel labels.</param>
    /// <returns>Null when the plan could not be read.</returns>
    public static CwPlan? Read(Wall wall, CurtainLayout layout)
    {
        try { return Cut(wall, layout); }
        // The drawing has a fallback; an unreadable plan must not lose the legend.
        catch (Exception) { return null; }
    }

    private static CwPlan? Cut(Wall wall, CurtainLayout layout)
    {
        if (wall.CurtainGrid is not { } grid || wall.Location is not LocationCurve { Curve: var curve }
            || layout.Panels.Count == 0) return null;
        var doc = wall.Document;

        // The same left end as the layout's U = 0 (CurtainCollector).
        var left = curve.GetEndPoint(wall.Flipped ? 0 : 1);
        var chord = curve.GetEndPoint(wall.Flipped ? 1 : 0) - left;
        chord = new XYZ(chord.X, chord.Y, 0);
        if (chord.GetLength() < FaceTolerance) return null;
        var along = chord.Normalize();
        // Towards the interior: the exterior is Z x tangent, negated when flipped, and along runs against that tangent.
        var inwards = XYZ.BasisZ.CrossProduct(along);
        (double X, double Y) Flat(XYZ p) => (Mm((p - left).DotProduct(along)), Mm((p - left).DotProduct(inwards)));

        var panels = grid.GetPanelIds().Select(id => Content(doc, id)).Select(e => CurtainCollector.Solids(e.get_Geometry(new Options())).ToList()).ToList();
        var mullions = grid.GetMullionIds().Select(id => CurtainCollector.Solids(doc.GetElement(id).get_Geometry(new Options())).ToList()).ToList();

        // Layout V = 0 is the lowest point of any cell or mullion, which need not be the wall's base.
        var develop = CurtainCollector.Developer(curve, wall.Flipped);
        var (bottom, corner) = Origin(grid, mullions, develop);
        var lowest = layout.Panels.Min(p => p.V0);
        var row = PanelNumbering.Number(layout).Where(p => p.Rect.V0 - lowest <= RowToleranceMm).ToList();
        var cutV = (lowest + row.Min(p => p.Rect.V1)) / 2;
        var z = Feet(bottom + cutV);

        var parts = new List<CwPlanPart>();
        foreach (var solids in panels)
        {
            var cut = solids.SelectMany(s => Sections(s, z))
                .Select(points => (Points: points, Outline: CurtainCollector.Simplify(points.Select(Flat).ToList())))
                .Where(c => c.Outline.Count >= 3)
                .OrderByDescending(c => Area(c.Outline))
                .ToList();
            if (cut.Count == 0) continue;

            // A panel made of several solids (a door) is labelled once, on its largest piece.
            var middle = cut[0].Points.Average(p => develop(p).U) - corner;
            var (rect, label) = row.FirstOrDefault(p => middle >= p.Rect.U0 && middle <= p.Rect.U1);
            parts.AddRange(cut.Select((c, i) =>
                new CwPlanPart(c.Outline, rect?.Kind ?? CwKind.Panel, i == 0 ? label : null)));
        }
        foreach (var solid in mullions.SelectMany(s => s))
            parts.AddRange(Sections(solid, z)
                .Select(points => CurtainCollector.Simplify(points.Select(Flat).ToList()))
                .Where(outline => outline.Count >= 3)
                .Select(outline => new CwPlanPart(outline, CwKind.Mullion, null)));

        return parts.Count == 0
            ? null
            : new CwPlan(parts, Mm(chord.GetLength()), curve is Arc arc ? Mm(arc.Radius) : null);
    }

    /// <summary>A wall used as a panel has its geometry on that wall, not on the grid's placeholder.</summary>
    private static Element Content(Document doc, ElementId id)
    {
        var element = doc.GetElement(id);
        return element is Panel panel && doc.GetElement(panel.FindHostPanel()) is Wall host ? host : element;
    }

    /// <summary>The height (mm) of the layout's V = 0 and the developed length (mm) of its U = 0.</summary>
    private static (double Bottom, double Corner) Origin(CurtainGrid grid, List<List<Solid>> mullions,
        Func<XYZ, (double U, double V)> develop)
    {
        var points = mullions.SelectMany(s => s).SelectMany(Points).ToList();
        foreach (var u in grid.GetUGridLineIds().Append(ElementId.InvalidElementId))
        foreach (var v in grid.GetVGridLineIds().Append(ElementId.InvalidElementId))
        {
            try
            {
                points.AddRange(grid.GetCell(u, v).CurveLoops.Cast<CurveArray>()
                    .SelectMany(loop => loop.Cast<Curve>()).SelectMany(c => c.Tessellate()));
            }
            // No cell here: merged into a neighbour, or outside an edited profile.
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
        }
        var developed = points.Select(develop).ToList();
        return (developed.Min(p => p.V), developed.Min(p => p.U));
    }

    /// <summary>
    /// The outlines of a solid at height <paramref name="z"/>: the outer loops of the faces the cut leaves, or the
    /// convex hull of the whole solid when Revit cannot cut it.
    /// </summary>
    private static IEnumerable<List<XYZ>> Sections(Solid solid, double z)
    {
        var all = Points(solid).ToList();
        if (all.Count == 0 || all.Min(p => p.Z) >= z || all.Max(p => p.Z) <= z) return [];

        try
        {
            var upper = BooleanOperationsUtils.CutWithHalfSpace(solid,
                Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, z)));
            var loops = (upper?.Faces.Cast<Face>() ?? [])
                .OfType<PlanarFace>()
                .Where(f => Math.Abs(f.FaceNormal.Z) > 1 - FaceTolerance && Math.Abs(f.Origin.Z - z) < FaceTolerance)
                // The outer loop is the longest one; the others are holes.
                .Select(f => f.GetEdgesAsCurveLoops().MaxBy(l => l.GetExactLength())!)
                .Select(loop => loop.SelectMany(c => c.Tessellate().SkipLast(1)).ToList())
                .ToList();
            if (loops.Count > 0) return loops;
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { }

        return [Hull(all, z)];
    }

    /// <summary>The XY convex hull of the points, laid at height <paramref name="z"/> (feet).</summary>
    internal static List<XYZ> Hull(IReadOnlyCollection<XYZ> points, double z) =>
        // In mm: the hull's simplification drops anything within 1 unit.
        CurtainCollector.ConvexHull(points.Select(p => (Mm(p.X), Mm(p.Y))).ToList())
            .Select(p => new XYZ(Feet(p.U), Feet(p.V), z)).ToList();

    private static IEnumerable<XYZ> Points(Solid solid) => solid.Edges.Cast<Edge>().SelectMany(e => e.Tessellate());

    private static double Area(List<(double U, double V)> outline) => Math.Abs(outline.Select((a, i) =>
    {
        var b = outline[(i + 1) % outline.Count];
        return a.U * b.V - b.U * a.V;
    }).Sum()) / 2;

    private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);

    private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
}
