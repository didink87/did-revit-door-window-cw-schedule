namespace DwcSchedule.Core.Tests;

public class CurtainPlanTests
{
    private const int Scale = 50;

    private static ScheduleItem Item(CwArc? arc = null) =>
        new("k", ScheduleCategory.CurtainWall, "uid", "CW-01", "Family", "Type", 3000, 3000, 0, false, 1, [],
            new Dictionary<string, string>(),
            new CurtainLayout([new CwRect(0, 0, 3000, 3000, "Glazed", CwKind.Panel)], [], arc), 1, [1], []);

    private static CwPlanPart Part(double x0, double y0, double x1, double y1, CwKind kind = CwKind.Panel,
        string? label = null) => new([(x0, y0), (x1, y0), (x1, y1), (x0, y1)], kind, label);

    /// <summary>Two panels set back towards the interior around a mullion at the chord middle.</summary>
    private static CwPlan Plan(double? radius = null) => new(
        [Part(0, 0, 950, 25), Part(950, -50, 1050, 100, CwKind.Mullion), Part(1050, 0, 2000, 25)], 2000, radius);

    /// <summary>The lines the plan adds: everything below the floor.</summary>
    private static List<LinePrim> PlanLines(IEnumerable<Primitive> primitives) =>
        primitives.OfType<LinePrim>().Where(l => l.A.Y < 0 && l.B.Y < 0).ToList();

    [Fact]
    public void Plan_parts_replace_arc()
    {
        var built = CurtainElevation.Build(Item(new CwArc(1952, 60)), false, Scale, Plan());
        var lines = PlanLines(built.Primitives);

        Assert.Equal(12, lines.Count);
        Assert.Equal(4, lines.Count(l => l.Kind == LineKind.Mullion));
        Assert.Equal(8, lines.Count(l => l.Kind == LineKind.PlanPanel));
        // Closed outline of the mullion: x from -50 to 50, 150 deep, its far side at the top of the plan.
        var top = built.Plan!.MaxY;
        Pt a = new(-50, top - 150), b = new(50, top - 150), c = new(50, top), d = new(-50, top);
        Assert.Equal(
            [
                new LinePrim(a, b, LineKind.Mullion), new LinePrim(b, c, LineKind.Mullion),
                new LinePrim(c, d, LineKind.Mullion), new LinePrim(d, a, LineKind.Mullion)
            ], lines.Where(l => l.Kind == LineKind.Mullion));
        Assert.Single(built.Primitives.OfType<TextPrim>(), t => t.Text == "DEVELOPED");
    }

    [Fact]
    public void Plan_puts_exterior_at_the_bottom()
    {
        var plan = new CwPlan([Part(0, 500, 100, 520), Part(900, -20, 1000, 0, CwKind.Mullion)], 1000, null);
        var lines = PlanLines(CurtainElevation.Build(Item(), false, Scale, plan).Primitives);

        // Y is positive towards the interior, so the larger Y is higher on the sheet.
        Assert.True(lines.Where(l => l.Kind == LineKind.PlanPanel).Min(l => l.A.Y)
            > lines.Where(l => l.Kind == LineKind.Mullion).Max(l => l.A.Y));
    }

    [Fact]
    public void Plan_label_sits_outside_the_part()
    {
        var plan = new CwPlan([Part(0, 0, 400, 25, label: "P7"), Part(400, 0, 1000, 25)], 1000, null);
        var built = CurtainElevation.Build(Item(), false, Scale, plan);

        var label = Assert.Single(built.Primitives.OfType<TextPrim>(), t => t.Text == "P7");
        var panelBottom = built.Plan!.MaxY - 25;
        Assert.Equal(new Pt(-300, panelBottom - 25), label.TopLeft);
        Assert.True(built.Plan.MinY <= label.TopLeft.Y - 100);
        Assert.DoesNotContain(built.Primitives.OfType<TextPrim>(), t => t.Text == "DEVELOPED");
    }

    [Fact]
    public void Plan_label_goes_above_when_the_exterior_is_up()
    {
        var plan = new CwPlan([Part(0, 0, 1000, 25, label: "P7")], 1000, null, true);
        var built = CurtainElevation.Build(Item(), false, Scale, plan);

        var label = Assert.Single(built.Primitives.OfType<TextPrim>(), t => t.Text == "P7");
        var panelTop = PlanLines(built.Primitives).Max(l => l.A.Y);
        // The whole text is above the panel and still inside the plan box, below the elevation.
        Assert.True(label.TopLeft.Y - 100 * LegendComposer.LineHeightRatio >= panelTop);
        Assert.Equal(built.Plan!.MaxY, label.TopLeft.Y);
        Assert.Equal(-400, built.Plan.MaxY);
    }

    [Fact]
    public void Plan_label_clears_a_tilted_part_only_where_the_text_is()
    {
        // A facet rising 500 over 1000: under a "P1" (120 wide) it is at most 30 below its middle.
        var plan = new CwPlan([new CwPlanPart([(0, 0), (1000, 500), (1000, 525), (0, 25)], CwKind.Panel, "P1")], 1000, null);
        var built = CurtainElevation.Build(Item(), false, Scale, plan);

        var label = Assert.Single(built.Primitives.OfType<TextPrim>(), t => t.Text == "P1" && t.TopLeft.Y < 0);
        var lowest = PlanLines(built.Primitives).Min(l => l.A.Y);
        Assert.Equal(lowest + 220 - 25, label.TopLeft.Y, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_is_centred_under_dimensions(bool dimensions)
    {
        var item = Item();
        // An end mullion sticks out past the chord, so the outlines are not centred on the chord middle.
        var plan = new CwPlan([Part(-100, -50, 0, 50, CwKind.Mullion), Part(0, 0, 2000, 25)], 2000, null);
        var (primitives, content, box) = CurtainElevation.Build(item, dimensions, Scale, plan);

        Assert.Equal((-1050d, 1050d), (box!.MinX, box.MaxX));
        Assert.Equal(dimensions ? -1200 : -400, box.MaxY);
        Assert.Equal(box.MaxY - 100, box.MinY);

        var drawing = LegendComposer.Compose(item,
            ScheduleSettings.Default with { Scale = Scale, Dimensions = dimensions }, content, box, primitives);
        Assert.All(drawing.Primitives.OfType<DimPrim>().Where(d => d.Axis == DimAxis.Horizontal),
            d => Assert.True(box.MaxY < d.A.Y + d.OffsetMm));
        Assert.True(drawing.Bounds.MinY < box.MinY);
    }

    [Fact]
    public void Radius_text_only_when_radius()
    {
        var without = CurtainElevation.Build(Item(), false, Scale, Plan());
        Assert.DoesNotContain(without.Primitives.OfType<TextPrim>(), t => t.Text.StartsWith('R'));

        var with = CurtainElevation.Build(Item(), false, Scale, Plan(1952.4));
        var radius = Assert.Single(with.Primitives.OfType<TextPrim>(), t => t.Text == "R 1952");
        Assert.True(radius.TopLeft.Y < PlanLines(with.Primitives).Min(l => l.A.Y));
        Assert.True(with.Plan!.MinY < radius.TopLeft.Y);
    }

    [Fact]
    public void Radius_text_stays_below_labels()
    {
        // A label on a thin panel hangs below its outline.
        var plan = new CwPlan([Part(0, 0, 1000, 25, label: "P9")], 1000, 1952);
        var texts = CurtainElevation.Build(Item(), false, Scale, plan).Primitives.OfType<TextPrim>().ToList();

        var label = texts.Single(t => t.Text == "P9");
        var radius = texts.Single(t => t.Text == "R 1952");
        Assert.True(radius.TopLeft.Y <= label.TopLeft.Y - 100);
    }

    [Fact]
    public void Rotate180_is_not_a_mirror()
    {
        var rotated = CurtainPlan.Rotate180(new CwPlan(
            [new CwPlanPart([(100, 10), (300, -40)], CwKind.Door, "P2")], 1000, 1952));

        var part = Assert.Single(rotated.Parts);
        Assert.Equal([(900d, -10d), (700d, 40d)], part.Outline);
        Assert.Equal((CwKind.Door, "P2"), (part.Kind, part.Label));
        Assert.Equal((1000d, 1952d), (rotated.ChordMm, rotated.RadiusMm));
        Assert.True(rotated.ExteriorUp);
        Assert.False(CurtainPlan.Rotate180(rotated).ExteriorUp);
    }

    [Fact]
    public void Null_plan_keeps_arc()
    {
        var built = CurtainElevation.Build(Item(new CwArc(3000, 60)), false, Scale, null);

        Assert.Equal(24, PlanLines(built.Primitives).Count);
        Assert.Single(built.Primitives.OfType<TextPrim>(), t => t.Text == "R 3000");
        Assert.NotNull(built.Plan);
        Assert.Null(CurtainElevation.Build(Item(), false, Scale).Plan);
    }
}
