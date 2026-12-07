using DwcSchedule.Core;
using Xunit;

namespace DwcSchedule.Core.Tests;

public class CurtainElevationTests
{
    private static CwRect Panel(double u0, double v0, double u1, double v1, CwKind kind = CwKind.Panel,
        string type = "Glazed", IReadOnlyList<(double U, double V)>? outline = null) =>
        new(u0, v0, u1, v1, type, kind, outline);

    /// <summary>2 columns x 2 rows, 3000 x 3000.</summary>
    private static CurtainLayout Grid() => new(
        [
            Panel(0, 0, 1000, 2000), Panel(1000, 0, 3000, 2000),
            Panel(0, 2000, 1000, 3000), Panel(1000, 2000, 3000, 3000)
        ],
        [new CwRect(975, 0, 1025, 3000, "M1", CwKind.Mullion)]);

    private static CurtainLayout One(CwRect panel) => new([panel], []);

    private static ScheduleItem Item(CurtainLayout layout) =>
        new("k", ScheduleCategory.CurtainWall, "uid", "CW-01", "Family", "Type", 3000, 3000, 0, false, 1, [],
            new Dictionary<string, string>(), layout, 1, [1], []);

    private static (IReadOnlyList<Primitive> Primitives, Box Content, Box? Plan) Build(CurtainLayout layout,
        bool dimensions = false) =>
        CurtainElevation.Build(Item(layout), dimensions, 50);

    private static List<LinePrim> Lines(IEnumerable<Primitive> p, LineKind kind) =>
        p.OfType<LinePrim>().Where(l => l.Kind == kind).ToList();

    private static readonly (double U, double V)[] Triangle = [(0, 0), (3000, 0), (0, 3000)];

    [Fact]
    public void Content_box_centered_on_floor() =>
        Assert.Equal(new Box(-1500, 0, 1500, 3000), Build(Grid()).Content);

    [Fact]
    public void Each_panel_and_mullion_gets_four_outline_lines()
    {
        var p = Build(Grid()).Primitives;
        Assert.Equal(16, Lines(p, LineKind.Outline).Count);
        Assert.Equal(4, Lines(p, LineKind.Mullion).Count);
        Assert.Contains(new LinePrim(new Pt(-1500, 0), new Pt(-500, 0), LineKind.Outline), p);
    }

    [Fact]
    public void Chain_dimensions_per_column_and_row()
    {
        var dims = Build(Grid(), true).Primitives.OfType<DimPrim>().ToList();
        Assert.Equal(
            [
                new DimPrim(new Pt(-1500, 0), new Pt(-500, 0), -400, DimAxis.Horizontal),
                new DimPrim(new Pt(-500, 0), new Pt(1500, 0), -400, DimAxis.Horizontal),
                new DimPrim(new Pt(1500, 0), new Pt(1500, 2000), 400, DimAxis.Vertical),
                new DimPrim(new Pt(1500, 2000), new Pt(1500, 3000), 400, DimAxis.Vertical)
            ], dims);
        Assert.Empty(Build(Grid()).Primitives.OfType<DimPrim>());
    }

    [Fact]
    public void Tiny_segments_not_dimensioned()
    {
        var layout = new CurtainLayout([Panel(0, 0, 1000, 3000), Panel(1015, 0, 3000, 3000)], []);
        var widths = Build(layout, true).Primitives.OfType<DimPrim>()
            .Where(d => d.Axis == DimAxis.Horizontal).Select(d => d.B.X - d.A.X);
        Assert.Equal([1000, 1985], widths);
    }

    [Fact]
    public void Edges_within_tolerance_merge()
    {
        var layout = new CurtainLayout([Panel(0, 0, 1000, 1500), Panel(0, 1500, 1004, 3000)], []);
        Assert.Single(Build(layout, true).Primitives.OfType<DimPrim>(), d => d.Axis == DimAxis.Horizontal);
    }

    [Fact]
    public void Diagonal_edges_are_not_dimensioned()
    {
        var layout = One(Panel(0, 0, 3000, 3000, outline: [(0, 0), (3000, 1000), (1000, 3000)]));
        Assert.Empty(Build(layout, true).Primitives.OfType<DimPrim>());
    }

    [Theory]
    [InlineData(CwKind.Door)]
    [InlineData(CwKind.Window)]
    public void Door_and_window_panels_get_swing_V(CwKind kind)
    {
        var swing = Lines(Build(One(Panel(0, 0, 1000, 2000, kind))).Primitives, LineKind.Swing);
        Assert.Equal(2, swing.Count);
        Assert.All(swing, l => Assert.Equal(new Pt(-1500, 1000), l.B));
    }

    [Fact]
    public void Every_panel_is_numbered()
    {
        var texts = Build(Grid()).Primitives.OfType<TextPrim>().ToList();
        Assert.Equal(["P1", "P2", "P3", "P4"], texts.Select(t => t.Text).Order());
        Assert.Contains(new TextPrim(new Pt(-1000, 2550), "P1", TextSize.Body, true), texts);

        var same = new CurtainLayout([Panel(0, 0, 1500, 3000), Panel(1500, 0, 3000, 3000)], []);
        Assert.Equal(["P1", "P1"], Build(same).Primitives.OfType<TextPrim>().Select(t => t.Text));
    }

    [Fact]
    public void Empty_panel_drawn_with_cross()
    {
        var p = Build(One(Panel(0, 0, 3000, 3000, CwKind.EmptyPanel))).Primitives;
        Assert.Equal(4, Lines(p, LineKind.Outline).Count);
        Assert.Equal(2, Lines(p, LineKind.Table).Count);
    }

    [Fact]
    public void Wall_panel_outlined_and_numbered()
    {
        var p = Build(One(Panel(0, 0, 3000, 3000, CwKind.WallPanel))).Primitives;
        Assert.Equal(4, Lines(p, LineKind.Outline).Count);
        Assert.Equal("P1", Assert.Single(p.OfType<TextPrim>()).Text);
        Assert.Equal(5, p.Count);
    }

    [Fact]
    public void Mirror_flips_u()
    {
        var r = Assert.Single(One(Panel(0, 0, 1000, 2000)).Mirror(3000).Panels);
        Assert.Equal((2000d, 3000d), (r.U0, r.U1));
    }

    [Fact]
    public void Polygon_panel_follows_outline()
    {
        var layout = new CurtainLayout(
            [Panel(0, 0, 3000, 3000, outline: Triangle)],
            [new CwRect(0, 0, 3000, 3000, "M1", CwKind.Mullion, Triangle)]);
        var p = Build(layout).Primitives;
        Assert.Equal(3, Lines(p, LineKind.Outline).Count);
        Assert.Equal(3, Lines(p, LineKind.Mullion).Count);
        Assert.Contains(new LinePrim(new Pt(1500, 0), new Pt(-1500, 3000), LineKind.Outline), p);
    }

    [Fact]
    public void Mirror_flips_outline()
    {
        var mirrored = new CurtainLayout([Panel(0, 0, 3000, 3000, outline: Triangle)], [], new CwArc(5000, 34))
            .Mirror(3000);
        Assert.Equal([(3000d, 0d), (0d, 0d), (3000d, 3000d)], mirrored.Panels[0].Outline!);
        Assert.Equal(new CwArc(5000, 34, true), mirrored.Arc);
        Assert.Equal(new CwArc(5000, 34), mirrored.Mirror(3000).Arc);
    }

    [Fact]
    public void Arc_draws_developed_label_and_plan()
    {
        var flat = Build(Grid(), true);
        var curved = Build(Grid() with { Arc = new CwArc(3000, 180 / Math.PI) }, true);
        var added = curved.Primitives.Except(flat.Primitives).ToList();

        var label = Assert.Single(added.OfType<TextPrim>(), t => t.Text == "DEVELOPED");
        Assert.True(label.TopLeft.Y > 3000);
        var radius = Assert.Single(added.OfType<TextPrim>(), t => t.Text == "R 3000");
        var plan = added.OfType<LinePrim>().ToList();
        Assert.Equal(24, plan.Count);
        var chord = 6000 * Math.Sin(0.5);
        Assert.Equal(-chord / 2, plan[0].A.X, 6);
        Assert.Equal(chord / 2, plan[^1].B.X, 6);
        Assert.True(plan.Max(l => Math.Max(l.A.Y, l.B.Y)) < -400);
        Assert.True(radius.TopLeft.Y < plan.Min(l => Math.Min(l.A.Y, l.B.Y)));
        Assert.Equal(flat.Content, curved.Content);
        Assert.Null(flat.Plan);
        Assert.Equal((-chord / 2, chord / 2), (curved.Plan!.MinX, curved.Plan.MaxX));
        Assert.True(curved.Plan.MinY < radius.TopLeft.Y);
        Assert.Equal(plan.Max(l => Math.Max(l.A.Y, l.B.Y)), curved.Plan.MaxY);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Arc_plan_bulges_by_concavity(bool concave)
    {
        var arc = Build(Grid() with { Arc = new CwArc(3000, 60, concave) }).Primitives.OfType<LinePrim>()
            .TakeLast(24).ToList();
        var end = arc[0].A.Y;
        var middle = arc[11].B.Y;
        // The exterior viewer is below the plan: convex dips towards them, concave away.
        Assert.Equal(concave, middle > end);
        Assert.Equal(3000 * (1 - Math.Cos(Math.PI / 6)), Math.Abs(middle - end), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Arc_plan_sits_below_overall_width_dimension(bool concave)
    {
        var item = Item(Grid() with { Arc = new CwArc(3000, 90, concave) });
        var (primitives, content, plan) = CurtainElevation.Build(item, true, 50);

        var drawing = LegendComposer.Compose(item, ScheduleSettings.Default with { Scale = 50, Dimensions = true },
            content, plan, primitives);

        var overall = Assert.Single(drawing.Primitives.OfType<DimPrim>(),
            d => d.Axis == DimAxis.Horizontal && d.B.X - d.A.X == 3000);
        Assert.True(plan!.MaxY < overall.A.Y + overall.OffsetMm);
        // Tables and frame stay clear of the plan.
        var tableTop = drawing.Primitives.OfType<LinePrim>()
            .Where(l => l.Kind == LineKind.Table && l.A.Y < 0).Max(l => Math.Max(l.A.Y, l.B.Y));
        Assert.True(tableTop < plan.MinY);
        Assert.True(drawing.Bounds.MinY < plan.MinY);
    }
}
