using System.Globalization;

namespace DwcSchedule.Core;

/// <summary>
/// Draws a curtain wall elevation from its layout, standing on y = 0 and centred on x = 0. A curved wall is
/// drawn developed. Below the dimensions goes the real plan when one is given, else a small plan of the arc.
/// </summary>
public static class CurtainElevation
{
    private const double EdgeToleranceMm = 5;
    private const double MinSegmentMm = 20;
    private const int ArcSegments = 24;

    /// <returns>
    /// All primitives, the box of the elevation, and the box of the plan (null for a straight wall without one).
    /// Pass them to <see cref="LegendComposer.Compose"/> as extra, content and plan.
    /// </returns>
    public static (IReadOnlyList<Primitive> Primitives, Box Content, Box? Plan) Build(ScheduleItem item,
        bool dimensions, int scale, CwPlan? plan = null)
    {
        var layout = item.Layout ?? new CurtainLayout([], []);
        var half = item.WidthMm / 2;
        var primitives = new List<Primitive>();
        Pt At(double u, double v) => new(u - half, v);
        void Line(Pt a, Pt b, LineKind kind) => primitives.Add(new LinePrim(a, b, kind));

        void Edges(CwRect r, LineKind kind)
        {
            foreach (var (a, b) in Sides(r))
                Line(At(a.U, a.V), At(b.U, b.V), kind);
        }

        foreach (var (panel, label) in PanelNumbering.Number(layout))
        {
            Edges(panel, LineKind.Outline);
            var middle = (panel.V0 + panel.V1) / 2;
            if (panel.Kind == CwKind.EmptyPanel)
            {
                Line(At(panel.U0, panel.V0), At(panel.U1, panel.V1), LineKind.Table);
                Line(At(panel.U0, panel.V1), At(panel.U1, panel.V0), LineKind.Table);
            }
            else if (panel.Kind is CwKind.Door or CwKind.Window)
            {
                // The layout has no hinge side; the V always points left.
                Line(At(panel.U1, panel.V1), At(panel.U0, middle), LineKind.Swing);
                Line(At(panel.U1, panel.V0), At(panel.U0, middle), LineKind.Swing);
            }
            primitives.Add(new TextPrim(At((panel.U0 + panel.U1) / 2, middle + LegendComposer.BodyText * scale / 2),
                label, TextSize.Body, true));
        }
        foreach (var mullion in layout.Mullions)
            Edges(mullion, LineKind.Mullion);

        var parts = layout.Panels.Concat(layout.Mullions).ToList();
        var minX = parts.Select(r => r.U0 - half).Append(-half).Min();
        var maxX = parts.Select(r => r.U1 - half).Append(half).Max();
        var minY = parts.Select(r => r.V0).Append(0).Min();
        var maxY = parts.Select(r => r.V1).Append(item.HeightMm).Max();

        double gap = LegendComposer.DimensionGap * scale;
        if (dimensions)
        {
            var sides = layout.Panels.SelectMany(Sides).ToList();
            var columns = Boundaries(sides
                .Where(s => Math.Abs(s.A.U - s.B.U) <= EdgeToleranceMm && Math.Abs(s.A.V - s.B.V) > EdgeToleranceMm)
                .Select(s => s.A.U));
            var rows = Boundaries(sides
                .Where(s => Math.Abs(s.A.V - s.B.V) <= EdgeToleranceMm && Math.Abs(s.A.U - s.B.U) > EdgeToleranceMm)
                .Select(s => s.A.V));

            foreach (var (from, to) in Segments(columns))
                primitives.Add(new DimPrim(At(from, 0), At(to, 0), -gap, DimAxis.Horizontal));
            foreach (var (from, to) in Segments(rows))
                primitives.Add(new DimPrim(new Pt(half, from), new Pt(half, to), gap, DimAxis.Vertical));
        }

        double textHeight = LegendComposer.BodyText * scale;
        if (layout.Arc is not null)
            primitives.Add(new TextPrim(new Pt(0, maxY + gap + textHeight), "DEVELOPED", TextSize.Body, true));

        // Below the chain dimensions and the overall width dimension the composer adds under them.
        var top = Math.Min(minY, 0) - (dimensions ? 3 * gap : gap);
        var planBox = plan is { Parts.Count: > 0 } ? RealPlan(primitives, plan, top, textHeight)
            : layout.Arc is { } arc ? ArcPlan(primitives, arc, top, textHeight)
            : null;

        return (primitives, new Box(minX, minY, maxX, maxY), planBox);
    }

    /// <summary>
    /// The cut panels and mullions, centred on x = 0 with their highest point (a label included) at
    /// <paramref name="top"/>. Labels go on the exterior side of their part, which would otherwise be hidden by them.
    /// </summary>
    private static Box RealPlan(List<Primitive> primitives, CwPlan plan, double top, double textHeight)
    {
        var all = plan.Parts.SelectMany(p => p.Outline).ToList();
        var dx = -(all.Min(p => p.X) + all.Max(p => p.X)) / 2;

        var blockHeight = textHeight * LegendComposer.LineHeightRatio;
        var clearance = textHeight / 4;
        var labels = new List<(double X, double Top, string Text)>();
        foreach (var part in plan.Parts)
        {
            if (part.Label is null)
                continue;
            var x = (part.Outline.Min(p => p.X) + part.Outline.Max(p => p.X)) / 2;
            var half = LegendComposer.CharWidthRatio * textHeight * part.Label.Length / 2;
            var (low, high) = Extent(part.Outline, x - half, x + half);
            labels.Add((x, plan.ExteriorUp ? high + clearance + blockHeight : low - clearance, part.Label));
        }

        // Y points to the interior and the drawing's y points up, so the exterior ends up at the bottom.
        var highest = labels.Select(l => l.Top).Append(all.Max(p => p.Y)).Max();
        var dy = top - highest;

        foreach (var part in plan.Parts)
        {
            var points = part.Outline.Select(p => new Pt(p.X + dx, p.Y + dy)).ToList();
            // Thin: a pane is narrower than two heavy lines and would print as a black bar.
            var kind = part.Kind == CwKind.Mullion ? LineKind.Mullion : LineKind.PlanPanel;
            for (var i = 0; i < points.Count; i++)
                primitives.Add(new LinePrim(points[i], points[(i + 1) % points.Count], kind));
        }
        foreach (var (x, labelTop, text) in labels)
            primitives.Add(new TextPrim(new Pt(x + dx, labelTop + dy), text, TextSize.Body, true));

        var lowest = all.Min(p => p.Y) + dy;
        var bottom = labels.Select(l => l.Top - blockHeight + dy).Append(lowest).Min();
        if (plan.RadiusMm is { } radius)
            bottom = Radius(primitives, radius, Math.Min(lowest - textHeight, bottom), textHeight);

        return new Box(all.Min(p => p.X) + dx, bottom, all.Max(p => p.X) + dx, top);
    }

    /// <summary>The lowest and highest y of a closed outline between two x positions.</summary>
    private static (double Low, double High) Extent(IReadOnlyList<(double X, double Y)> outline, double from, double to)
    {
        var heights = new List<double>();
        for (var i = 0; i < outline.Count; i++)
        {
            var (a, b) = (outline[i], outline[(i + 1) % outline.Count]);
            if (a.X >= from && a.X <= to)
                heights.Add(a.Y);
            foreach (var x in new[] { from, to })
                if ((a.X - x) * (b.X - x) < 0)
                    heights.Add(a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X));
        }
        return (heights.Min(), heights.Max());
    }

    private static Box ArcPlan(List<Primitive> primitives, CwArc arc, double top, double textHeight)
    {
        var sweep = arc.SweepDegrees * Math.PI / 180;
        Pt OnArc(int i)
        {
            var angle = sweep * ((double)i / ArcSegments - 0.5);
            // The viewer is below: a convex arc has its ends at the top, a concave one its middle.
            var drop = arc.Concave ? 1 - Math.Cos(angle) : Math.Cos(angle) - Math.Cos(sweep / 2);
            return new Pt(arc.RadiusMm * Math.Sin(angle), top - arc.RadiusMm * drop);
        }

        var points = Enumerable.Range(0, ArcSegments + 1).Select(OnArc).ToList();
        for (var i = 0; i < ArcSegments; i++)
            primitives.Add(new LinePrim(points[i], points[i + 1], LineKind.Outline));

        var bottom = Radius(primitives, arc.RadiusMm, points.Min(p => p.Y) - textHeight, textHeight);
        return new Box(points.Min(p => p.X), bottom, points.Max(p => p.X), points.Max(p => p.Y));
    }

    /// <summary>Writes the radius with its top at <paramref name="textTop"/> and returns the bottom of the text.</summary>
    private static double Radius(List<Primitive> primitives, double radiusMm, double textTop, double textHeight)
    {
        var radius = Math.Round(radiusMm, MidpointRounding.AwayFromZero);
        primitives.Add(new TextPrim(new Pt(0, textTop),
            string.Create(CultureInfo.InvariantCulture, $"R {radius}"), TextSize.Body, true));
        return textTop - textHeight * LegendComposer.LineHeightRatio;
    }

    private static IEnumerable<((double U, double V) A, (double U, double V) B)> Sides(CwRect r)
    {
        var points = r.Outline ?? [(r.U0, r.V0), (r.U1, r.V0), (r.U1, r.V1), (r.U0, r.V1)];
        return points.Select((p, i) => (p, points[(i + 1) % points.Count]));
    }

    /// <summary>Sorted positions; those within the tolerance of the one before them are the same boundary.</summary>
    private static List<double> Boundaries(IEnumerable<double> positions)
    {
        var result = new List<double>();
        foreach (var position in positions.Order())
            if (result.Count == 0 || position - result[^1] > EdgeToleranceMm)
                result.Add(position);
        return result;
    }

    private static IEnumerable<(double From, double To)> Segments(List<double> boundaries) =>
        boundaries.Zip(boundaries.Skip(1)).Where(s => s.Second - s.First >= MinSegmentMm);
}
