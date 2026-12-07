using DwcSchedule.Core;
using Xunit;

namespace DwcSchedule.Core.Tests;

public class LegendComposerTests
{
    private static ScheduleItem Item(
        ScheduleCategory category = ScheduleCategory.Door, double width = 900, double height = 2100,
        double sill = 0, CurtainLayout? layout = null, Dictionary<string, string>? fields = null) =>
        new("k", category, "uid", "D-01", "Family", "Type", width, height, sill, false, 2, ["Lobby"],
            fields ?? new Dictionary<string, string>(), layout, 1, [1, 2], []);

    private static ScheduleItem Window(double sill = 900) => Item(ScheduleCategory.Window, 1000, 1200, sill);

    private static Box Content(ScheduleItem i) =>
        new(-i.WidthMm / 2, i.SillMm, i.WidthMm / 2, i.SillMm + i.HeightMm);

    private static Drawing Compose(ScheduleItem item, ScheduleSettings? s = null, Box? plan = null,
        IReadOnlyList<Primitive>? extra = null) =>
        LegendComposer.Compose(item, s ?? ScheduleSettings.Default, Content(item), plan, extra ?? []);

    private static List<string> Texts(Drawing d) => d.Primitives.OfType<TextPrim>().Select(t => t.Text).ToList();

    /// <summary>Table texts grouped into rows by their top, top to bottom, left to right.</summary>
    private static List<string> Rows(Drawing d) => d.Primitives.OfType<TextPrim>()
        .Where(t => !t.Centered)
        .GroupBy(t => t.TopLeft.Y).OrderByDescending(g => g.Key)
        .Select(g => string.Join("|", g.OrderBy(t => t.TopLeft.X).Select(t => t.Text))).ToList();

    private static double TableHeight(Drawing d)
    {
        var ys = d.Primitives.OfType<LinePrim>().Where(l => l.Kind == LineKind.Table)
            .SelectMany(l => new[] { l.A.Y, l.B.Y }).ToList();
        return ys.Max() - ys.Min();
    }

    [Theory]
    [InlineData(0, 350, 50, -350, -50)]
    [InlineData(900, 500, 300, -500, 600)]
    [InlineData(0, -175, 0, 175, 0)]
    public void Elevation_offset_puts_anchor_on_axis_at_sill(double sill, double x, double y, double dx, double dy) =>
        Assert.Equal((dx, dy), LegendComposer.ElevationOffset(Item(sill: sill), new Pt(x, y)));

    [Fact]
    public void Measured_shape_is_dimensioned_and_the_table_keeps_the_parameters()
    {
        var item = Window();
        var drawn = new Box(-1100, 850, 1150, 2900);

        var d = LegendComposer.Compose(item, ScheduleSettings.Default, drawn, null, [], drawn);

        var dims = d.Primitives.OfType<DimPrim>().ToList();
        var width = dims.Single(p => p.Axis == DimAxis.Horizontal);
        Assert.Equal((-1100d, 1150d), (width.A.X, width.B.X));
        var height = dims.Single(p => p.Axis == DimAxis.Vertical && p.B.Y > 900);
        Assert.Equal((900d, 2900d), (height.A.Y, height.B.Y));
        Assert.Equal(Rows(Compose(item)), Rows(d));
    }

    [Fact]
    public void Curtain_component_table_lists_panels_and_mullions()
    {
        var layout = new CurtainLayout(
            [
                new CwRect(0, 0, 1000, 2000, "Glazed", CwKind.Panel),
                new CwRect(1000, 0, 2000, 2000, "Glazed", CwKind.Panel),
                new CwRect(2000, 0, 2900, 2000, "Single", CwKind.Door)
            ],
            Enumerable.Range(0, 6).Select(i => new CwRect(i * 500, 0, i * 500 + 50, 2000, "50x150", CwKind.Mullion)).ToList());
        var rows = Rows(Compose(Item(ScheduleCategory.CurtainWall, 2900, 2000, layout: layout)));

        Assert.Contains("P1|Panel|Glazed|1000 x 2000|2", rows);
        Assert.Contains("P2|Door|Single|900 x 2000|1", rows);
        Assert.Contains("50x150|6", rows);
    }

    [Fact]
    public void Doors_and_windows_have_no_component_table()
    {
        var layout = new CurtainLayout([new CwRect(0, 0, 900, 2100, "Glazed", CwKind.Panel)], []);
        Assert.DoesNotContain("P1", Texts(Compose(Item(layout: layout))));
    }

    [Fact]
    public void Dimensions_on_adds_width_height_sill()
    {
        Assert.Equal(3, Compose(Window()).Primitives.OfType<DimPrim>().Count());
        Assert.Equal(2, Compose(Item()).Primitives.OfType<DimPrim>().Count());
        Assert.Empty(Compose(Window(), new ScheduleSettings { Dimensions = false }).Primitives.OfType<DimPrim>());
    }

    [Fact]
    public void Negative_sill_dimension_kept()
    {
        var dims = Compose(Window(-200)).Primitives.OfType<DimPrim>();
        Assert.Contains(dims, d => d.Axis == DimAxis.Vertical && Math.Abs(d.B.Y - d.A.Y) == 200);
    }

    [Fact]
    public void Overall_dimensions_stay_outside_chain_dimensions()
    {
        var chain = new DimPrim(new Pt(-450, 0), new Pt(0, 0), -400, DimAxis.Horizontal);
        var overall = Compose(Item(), extra: [chain]).Primitives.OfType<DimPrim>()
            .Single(d => d != chain && d.Axis == DimAxis.Horizontal);
        Assert.Equal(-800, overall.A.Y + overall.OffsetMm);
    }

    [Fact]
    public void Floor_line_overhangs_content()
    {
        var floor = Compose(Window()).Primitives.OfType<LinePrim>().Single(l => l.Kind == LineKind.Floor);
        Assert.Equal((new Pt(-1000, 0), new Pt(1000, 0)), (floor.A, floor.B));
    }

    [Fact]
    public void Table_rows_follow_field_order_and_labels()
    {
        var s = new ScheduleSettings
        {
            TableFields = ["Count", "", "Width"],
            Labels = new Dictionary<string, string> { ["Width"] = "Lebar" }
        };
        Assert.Equal(["Count|2", "Lebar|900"], Rows(Compose(Item(), s)));
    }

    [Fact]
    public void Long_value_wraps_and_grows_row()
    {
        var item = Item(fields: new Dictionary<string, string> { ["Description"] = new string('x', 200) });
        var s = new ScheduleSettings { TableFields = ["Description"], Frame = false };
        var d = Compose(item, s);
        var value = d.Primitives.OfType<TextPrim>().Single(t => t.Text.StartsWith('x'));

        Assert.Contains("\n", value.Text);
        Assert.Equal(200, value.Text.Count(c => c == 'x'));
        var lines = value.Text.Split('\n');
        // Body text on paper 2.0 at 1:50: 100 high, 60 per character, 160 per line.
        Assert.True(value.TopLeft.X + lines.Max(l => l.Length) * 60 <= d.Bounds.MaxX);
        Assert.True(value.TopLeft.Y - lines.Length * 160 >= d.Bounds.MinY);
        Assert.Equal(lines.Length * 160, TableHeight(Compose(item, s with { TagStyle = TagStyle.None })), 6);
    }

    [Fact]
    public void Title_skips_empty_slots_and_takes_any_number()
    {
        var s = new ScheduleSettings
        {
            Title = [new("", "x"), new("Count", "Count: "), new("TypeMark", ""), new("Width", ""), new("Height", "")],
            TableFields = [],
            TagStyle = TagStyle.Line
        };
        Assert.Equal(["Count: 2", "D-01", "900", "2100"], Texts(Compose(Item(), s)));
    }

    [Fact]
    public void TagStyle_none_has_no_title()
    {
        var d = Compose(Item(), new ScheduleSettings { TagStyle = TagStyle.None });
        Assert.DoesNotContain(d.Primitives.OfType<TextPrim>(), t => t.Centered || t.Size == TextSize.Title);
    }

    [Theory]
    [InlineData(TagStyle.Square, 4)]
    [InlineData(TagStyle.Circle, 24)]
    [InlineData(TagStyle.Line, 1)]
    public void Tag_style_draws_its_outline_above_the_elevation(TagStyle style, int segments)
    {
        var d = Compose(Item(), new ScheduleSettings { TagStyle = style, TableFields = [], Frame = false });
        var tag = d.Primitives.OfType<LinePrim>().Where(l => l.Kind == LineKind.Table).ToList();
        Assert.Equal(segments, tag.Count);
        Assert.All(tag, l => Assert.True(l.A.Y > 2100 && l.B.Y > 2100));
    }

    [Fact]
    public void Table_sits_below_plan()
    {
        var plan = new Box(-1000, -2000, 1000, -1500);
        var d = Compose(Item(), new ScheduleSettings { TagStyle = TagStyle.None }, plan);
        Assert.All(d.Primitives.OfType<TextPrim>(), t => Assert.True(t.TopLeft.Y < plan.MinY));
        Assert.True(d.Bounds.MinX <= plan.MinX && d.Bounds.MaxX >= plan.MaxX);
    }

    [Fact]
    public void Frame_contains_everything()
    {
        var extra = new LinePrim(new Pt(-5000, 0), new Pt(5000, 3000), LineKind.Outline);
        var d = Compose(Window(), extra: [extra]);
        var b = d.Bounds;

        Assert.Contains(extra, d.Primitives);
        Assert.Equal(4, d.Primitives.OfType<LinePrim>().Count(l => l.Kind == LineKind.Frame));
        var points = d.Primitives.SelectMany(p => p switch
        {
            LinePrim l => new[] { l.A, l.B },
            TextPrim t => [t.TopLeft],
            DimPrim m => [m.A, m.B],
            _ => []
        });
        Assert.All(points, p => Assert.True(p.X >= b.MinX && p.X <= b.MaxX && p.Y >= b.MinY && p.Y <= b.MaxY));
        Assert.Equal(-5000 - 250, b.MinX);
    }

    [Fact]
    public void Paper_sizes_scale_with_view()
    {
        var s = new ScheduleSettings { TagStyle = TagStyle.None };
        Assert.Equal(2 * TableHeight(Compose(Item(), s)), TableHeight(Compose(Item(), s with { Scale = 100 })), 6);
    }

    [Fact]
    public void Numbering_top_to_bottom_shares_labels()
    {
        var layout = new CurtainLayout(
            [
                new CwRect(0, 0, 1000, 1000, "Glazed", CwKind.Panel),
                new CwRect(1000, 1000, 2000, 2000, "Solid", CwKind.Panel),
                new CwRect(0, 1000, 1000, 1998, "Glazed", CwKind.Panel),
                new CwRect(1000, 0, 2003, 1000, "Glazed", CwKind.Window)
            ], []);
        var numbered = PanelNumbering.Number(layout);

        Assert.Equal(["P1", "P2", "P1", "P3"], numbered.Select(n => n.Label));
        Assert.Equal([layout.Panels[2], layout.Panels[1], layout.Panels[0], layout.Panels[3]], numbered.Select(n => n.Rect));
    }
}
